using System;
using System.Threading;
using System.Threading.Tasks;
using NexShell.Terminal;
using Xunit;

namespace NexShell.Tests;

/// <summary>S1：连接中关闭标签竞态的生命周期闸门定向测试。</summary>
public sealed class ConnectionLifecycleTests
{
    [Fact]
    public void NewAttemptSupersedesInFlightAttempt()
    {
        var lifecycle = new ConnectionLifecycle();
        var first = lifecycle.Begin();
        Assert.True(lifecycle.IsCurrent(first.Epoch));

        var second = lifecycle.Begin();
        Assert.False(lifecycle.IsCurrent(first.Epoch));
        Assert.True(lifecycle.IsCurrent(second.Epoch));
        Assert.True(first.Token.IsCancellationRequested);
        Assert.False(second.Token.IsCancellationRequested);
        Assert.Throws<ConnectionSupersededException>(() => lifecycle.ThrowIfStale(first.Epoch));
        lifecycle.ThrowIfStale(second.Epoch);
    }

    [Fact]
    public void InvalidateCancelsAttemptAndKeepsSessionReusable()
    {
        var lifecycle = new ConnectionLifecycle();
        var attempt = lifecycle.Begin();
        lifecycle.Invalidate();

        Assert.False(lifecycle.IsCurrent(attempt.Epoch));
        Assert.True(attempt.Token.IsCancellationRequested);
        Assert.Throws<ConnectionSupersededException>(() => lifecycle.ThrowIfStale(attempt.Epoch));

        // 断开 ≠ 释放：重连必须能拿到新的有效代次。
        var retry = lifecycle.Begin();
        Assert.True(lifecycle.IsCurrent(retry.Epoch));
        Assert.NotEqual(attempt.Epoch, retry.Epoch);
    }

    [Fact]
    public void DisposePreventsAnyNewConnectionAttempt()
    {
        var lifecycle = new ConnectionLifecycle();
        var attempt = lifecycle.Begin();
        lifecycle.Dispose();

        Assert.False(lifecycle.IsCurrent(attempt.Epoch));
        Assert.Throws<ObjectDisposedException>(() => lifecycle.Begin());
        Assert.Throws<ConnectionSupersededException>(() => lifecycle.ThrowIfStale(attempt.Epoch));
    }

    [Fact]
    public void PublishUnderSyncRootCannotOutliveDisconnect()
    {
        var lifecycle = new ConnectionLifecycle();
        var attempt = lifecycle.Begin();

        // 模拟 TerminalSession：发布资源与 Disconnect 拆除共用 SyncRoot。
        var published = false;
        lock (lifecycle.SyncRoot)
        {
            lifecycle.Invalidate();     // Disconnect 先抢到锁
            if (lifecycle.IsCurrent(attempt.Epoch)) published = true;
        }
        Assert.False(published);

        // 反向顺序：先发布，再断开，断开必须能观察到并清理已发布资源。
        var next = lifecycle.Begin();
        var resources = new System.Collections.Generic.List<string>();
        lock (lifecycle.SyncRoot)
        {
            if (lifecycle.IsCurrent(next.Epoch)) resources.Add("ssh");
        }
        lock (lifecycle.SyncRoot)
        {
            lifecycle.Invalidate();
            resources.Clear();          // Disconnect 拆除
        }
        Assert.Empty(resources);
    }

    [Fact]
    public async Task ConcurrentInvalidateAndPublishAreMutuallyExclusive()
    {
        var lifecycle = new ConnectionLifecycle();
        var attempt = lifecycle.Begin();
        var overlap = 0;
        var inside = 0;
        var errors = 0;

        Task Publish() => Task.Run(() =>
        {
            for (var i = 0; i < 200; i++)
            {
                lock (lifecycle.SyncRoot)
                {
                    if (Interlocked.Increment(ref inside) != 1) Interlocked.Increment(ref overlap);
                    if (lifecycle.IsCurrent(attempt.Epoch)) Thread.SpinWait(20);
                    Interlocked.Decrement(ref inside);
                }
            }
        });

        Task Invalidate() => Task.Run(() =>
        {
            for (var i = 0; i < 50; i++)
            {
                lock (lifecycle.SyncRoot)
                {
                    if (Interlocked.Increment(ref inside) != 1) Interlocked.Increment(ref overlap);
                    lifecycle.Invalidate();
                    Interlocked.Decrement(ref inside);
                }
            }
        });

        try { await Task.WhenAll(Publish(), Invalidate()); }
        catch { Interlocked.Increment(ref errors); }

        Assert.Equal(0, errors);
        Assert.Equal(0, overlap);
        Assert.False(lifecycle.IsCurrent(attempt.Epoch));
    }
}
