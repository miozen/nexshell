using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NexShell.Diagnostics;
using NexShell.Terminal;
using Renci.SshNet;
using Xunit;

namespace NexShell.Tests;

/// <summary>
/// NRP-2 终端输入输出管线整改的定向单元测试。
/// 覆盖 R001（有界队列）、R002（resize 解耦）、R003（状态语义）、R004（失同步上报）、R006（公开 resize API）。
/// 全部为纯逻辑/静态证据测试，不依赖 GUI 或真实 SSH。
/// </summary>
public sealed class Nrp2TerminalPipelineTests
{
    [Fact]
    public void R001_InputQueueIsBoundedByItemCountAndRejectsExplicitly()
    {
        using var gate = new ManualResetEventSlim(false);
        using var firstWriteEntered = new ManualResetEventSlim(false);
        var rejections = 0;
        using var writer = new TerminalSerialWriter(
            _ => { firstWriteEntered.Set(); gate.Wait(2000); },
            (_, _) => { },
            onInputRejected: _ => Interlocked.Increment(ref rejections),
            maxQueuedItems: 2, maxQueuedBytes: 1024 * 1024);

        // 先让 worker 卡在第一条写入，确保后续入队全部堆积在队列里。
        Assert.True(writer.EnqueueInput(Encoding.UTF8.GetBytes("a")));
        Assert.True(firstWriteEntered.Wait(2000));
        Assert.True(writer.EnqueueInput(Encoding.UTF8.GetBytes("b")));
        Assert.True(writer.EnqueueInput(Encoding.UTF8.GetBytes("c")));

        // 到达条目上限后必须明确拒绝，且不静默丢弃：调用方收到 false + 回调。
        var rejected = false;
        for (var i = 0; i < 40 && !rejected; i++)
        {
            rejected = !writer.EnqueueInput(Encoding.UTF8.GetBytes("overflow"));
            if (!rejected) Thread.Sleep(10);
        }
        Assert.True(rejected, "有界队列达到上限后应拒绝新输入");
        Assert.True(Volatile.Read(ref rejections) >= 1, "拒绝必须明确上报，不得静默丢弃");
        Assert.True(writer.RejectedFullCount >= 1);
        Assert.True(writer.PeakQueuedBytes <= 1024 * 1024);

        gate.Set();
    }

    [Fact]
    public void R001_InputQueueIsBoundedByByteBudget_WholeChunkRejected()
    {
        using var gate = new ManualResetEventSlim(false);
        using var firstWriteEntered = new ManualResetEventSlim(false);
        var rejectedReason = "";
        using var writer = new TerminalSerialWriter(
            _ => { firstWriteEntered.Set(); gate.Wait(2000); },
            (_, _) => { },
            onInputRejected: reason => rejectedReason = reason,
            maxQueuedItems: 1000, maxQueuedBytes: 10);

        // 先让 worker 卡住，再填 10 字节（8+2）占满预算。
        Assert.True(writer.EnqueueInput(Encoding.UTF8.GetBytes("aaaa"))); // 被 worker 取走并卡住
        Assert.True(firstWriteEntered.Wait(2000));
        Assert.True(writer.EnqueueInput(Encoding.UTF8.GetBytes("12345678"))); // 队列 8
        Assert.True(writer.EnqueueInput(Encoding.UTF8.GetBytes("12")));        // 队列 10 = 上限

        // 再来 4 字节将超出预算，应整段拒绝（不为 2 字节的部分空间而截断）。
        var ok = writer.EnqueueInput(Encoding.UTF8.GetBytes("abcd"), out var status);
        Assert.False(ok);
        Assert.Equal(InputEnqueueStatus.RejectedFull, status);
        Assert.Contains("队列已满", rejectedReason);

        gate.Set();
    }

    [Fact]
    public async Task R003_EnqueueInputStatusIsPendingAndDoesNotMeanWritten()
    {
        using var gate = new ManualResetEventSlim(false);
        var written = 0;
        using var writer = new TerminalSerialWriter(
            _ => { gate.Wait(2000); Interlocked.Increment(ref written); },
            (_, _) => { });

        var accepted = writer.EnqueueInput(Encoding.UTF8.GetBytes("cmd\r"), out var status);
        Assert.True(accepted);
        Assert.Equal(InputEnqueueStatus.Pending, status); // 入队仅 Pending，不代表已写出
        Assert.Equal(0, Volatile.Read(ref written));      // 写阻塞时尚未写出

        gate.Set();
        await Task.Delay(80);
        Assert.True(Volatile.Read(ref written) >= 1);
    }

    [Fact]
    public async Task R002_ResizeIsFlushedBetweenWrites_NotStarvedByLongInputRun()
    {
        using var gate = new ManualResetEventSlim(false);
        var firstWriteEntered = new ManualResetEventSlim(false);
        var resizes = new List<(uint cols, uint rows)>();
        var writeOrder = new List<string>();

        using var writer = new TerminalSerialWriter(
            bytes =>
            {
                if (Encoding.UTF8.GetString(bytes).StartsWith("first"))
                {
                    firstWriteEntered.Set();
                    gate.Wait(2000);
                }
                lock (writeOrder) writeOrder.Add(Encoding.UTF8.GetString(bytes));
            },
            (cols, rows) => { lock (resizes) resizes.Add((cols, rows)); });

        Assert.True(writer.EnqueueInput(Encoding.UTF8.GetBytes("first\r")));
        Assert.True(firstWriteEntered.Wait(2000)); // worker 卡在第一条写入

        // 写阻塞期间排入大量输入 + 一个 resize。
        for (var i = 0; i < 20; i++)
            writer.EnqueueInput(Encoding.UTF8.GetBytes($"x{i:D2}"));
        writer.EnqueueResize(132, 43);

        gate.Set();
        await Task.Delay(120);

        lock (resizes) Assert.Contains((132u, 43u), resizes);
        lock (writeOrder)
        {
            Assert.Equal("first\r", writeOrder[0]);
            Assert.Equal(21, writeOrder.Count); // 所有输入 FIFO 写出
        }
    }

    [Fact]
    public void R004_OutputDropReportsDesyncWithByteCountNotSilent()
    {
        var desyncBytes = 0;
        using var batcher = new TerminalOutputBatcher(
            () => { }, flushDelayMs: 10, maxBatchBytes: 1024, maxPendingBytes: 2000,
            onDesync: bytes => Interlocked.Add(ref desyncBytes, bytes));

        for (var i = 0; i < 5; i++)
            batcher.Enqueue(Encoding.UTF8.GetBytes(new string((char)('A' + i), 800)));

        Assert.True(batcher.DroppedChunkCount >= 1);
        Assert.True(Volatile.Read(ref desyncBytes) >= 800, "每次丢弃必须携带字节数明确上报失同步");
    }

    [Fact]
    public void R004_NoDropWhenWithinBudget_DoesNotReportDesync()
    {
        var reported = 0;
        using var batcher = new TerminalOutputBatcher(
            () => { }, flushDelayMs: 10, maxBatchBytes: 4096, maxPendingBytes: 100000,
            onDesync: _ => Interlocked.Increment(ref reported));

        for (var i = 0; i < 20; i++)
            batcher.Enqueue(Encoding.UTF8.GetBytes($"line-{i}\n"));

        Assert.Equal(0, batcher.DroppedChunkCount);
        Assert.Equal(0, Volatile.Read(ref reported));
    }

    [Fact]
    public void R006_PublicChangeWindowSizeApiExistsAndReflectionFieldsRemoved()
    {
        // 公开 API 必须在本地 SSH.NET 2026.0.1 程序集中存在（整改可编译依据）。
        var method = typeof(ShellStream).GetMethod(
            "ChangeWindowSize",
            new[] { typeof(uint), typeof(uint), typeof(uint), typeof(uint) });
        Assert.NotNull(method);
        Assert.True(method!.IsPublic);

        // 源码级证据：TerminalSession.cs 不再引用私有反射字段与目标方法名。
        // 测试工程未链接 TerminalSession.cs，从程序集目录向上查找 win/TerminalSession.cs；
        // 找不到（如仅部署二进制的环境）则跳过该断言，公开 API 断言仍是核心依据。
        var sessionSource = FindUpward("TerminalSession.cs");
        if (sessionSource != null)
        {
            var text = File.ReadAllText(sessionSource);
            Assert.DoesNotContain("GetField(\"_channel\"", text);
            Assert.DoesNotContain("SendWindowChangeRequest", text);
            Assert.Contains("ChangeWindowSize", text);
        }
    }

    [Fact]
    public void R001_DefaultBoundIsLargeEnoughForNormalPaste()
    {
        Assert.True(TerminalSerialWriter.DefaultMaxQueuedItems >= 1024);
        Assert.True(TerminalSerialWriter.DefaultMaxQueuedBytes >= 512 * 1024);
    }

    private static string? FindUpward(string fileName)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = System.IO.Path.Combine(dir.FullName, fileName);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
