using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NexShell.Terminal;
using Xunit;

namespace NexShell.Tests;

/// <summary>
/// NRP-3 可判定释放子集的定向单元测试（R010/R011）。
/// 全部为纯逻辑测试，不依赖 GUI、真实 SSH 或不可取消 I/O。
/// </summary>
public sealed class Nrp3LifecycleTests
{
    [Fact]
    public async Task R010_DisposeLetsWorkerConvergeAndReportsExited()
    {
        var writer = new TerminalSerialWriter(
            _ => { },
            (_, _) => { });

        Assert.True(writer.EnqueueInput(Encoding.UTF8.GetBytes("cmd\r")));
        await Task.Delay(60); // 让 worker 完成一次写

        writer.Dispose();

        Assert.True(await writer.WaitForWorkerExitAsync(TimeSpan.FromSeconds(2)),
            "正常场景 worker 应在 Dispose 后收敛");
        Assert.True(writer.WorkerExited, "释放后应能判定 worker 已退出");
    }

    [Fact]
    public void R010_DisposeDoesNotBlockCaller()
    {
        using var gate = new ManualResetEventSlim(false);
        using var writeEntered = new ManualResetEventSlim(false);
        var writer = new TerminalSerialWriter(
            _ => { writeEntered.Set(); gate.Wait(3000); },
            (_, _) => { });

        writer.EnqueueInput(Encoding.UTF8.GetBytes("blocking\r"));
        Assert.True(writeEntered.Wait(2000), "worker 应进入写");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        writer.Dispose(); // 不得等待卡在写里的 worker
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 500, $"Dispose 在写阻塞时仍应立即返回，实际 {sw.ElapsedMilliseconds}ms");
        Assert.False(writer.WorkerExited, "写阻塞期间 worker 未退出，不得虚报已释放");
        gate.Set();
    }

    [Fact]
    public async Task R010_BlockedWriteEventuallyConvergesAfterGateOpens()
    {
        using var gate = new ManualResetEventSlim(false);
        using var writeEntered = new ManualResetEventSlim(false);
        var writer = new TerminalSerialWriter(
            _ => { writeEntered.Set(); gate.Wait(3000); },
            (_, _) => { });

        writer.EnqueueInput(Encoding.UTF8.GetBytes("blocking\r"));
        Assert.True(writeEntered.Wait(2000));
        writer.Dispose();

        // 写仍阻塞：等待应超时且状态未退出（保持 Quarantined，不虚报 Released）。
        var convergedWhileBlocked = await writer.WaitForWorkerExitAsync(120);
        Assert.False(convergedWhileBlocked);
        Assert.False(writer.WorkerExited);

        // 底层写返回后 worker 收敛，状态转为可判定退出。
        gate.Set();
        Assert.True(await writer.WaitForWorkerExitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(writer.WorkerExited);
    }

    [Fact]
    public async Task R011_MultipleDisposeIsIdempotent()
    {
        var writer = new TerminalSerialWriter(_ => { }, (_, _) => { });
        writer.Dispose();
        writer.Dispose(); // 幂等，不抛
        Assert.True(await writer.WaitForWorkerExitAsync(TimeSpan.FromSeconds(2)));
    }
}
