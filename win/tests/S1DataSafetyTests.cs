using System.Threading;
using Xunit;

namespace NexShell.Tests;

/// <summary>S1：SCP 底层不可取消时，UI 不得给出假的「可取消」入口（任务卡 Running 的修复）。</summary>
[Collection("TransferTasks")]
public sealed class S1DataSafetyTests
{
    [Fact]
    public void NonCancellableTransferHidesCancelButton()
    {
        TransferTasks.Clear();
        using var cts = new CancellationTokenSource();
        var id = TransferTasks.Start(TransferTasks.Direction.Download, "app.bin", "/tmp/app.bin", "C:\\app.bin", 10,
            cancellation: cts, cancellable: false);

        var task = Assert.Single(TransferTasks.Items);
        Assert.False(task.CanCancel);
        TransferTasks.Cancel(id);
        Assert.False(cts.IsCancellationRequested);   // 不允许通过 UI 发出无人响应的取消
        Assert.Equal(TransferTasks.State.Running, task.State);
        TransferTasks.Clear();
    }

    [Fact]
    public void CancellableTransferStillRespondsToCancel()
    {
        TransferTasks.Clear();
        using var cts = new CancellationTokenSource();
        var id = TransferTasks.Start(TransferTasks.Direction.Upload, "app.bin", "C:\\app.bin", "/tmp/app.bin", 10,
            cancellation: cts, cancellable: true);

        Assert.True(Assert.Single(TransferTasks.Items).CanCancel);
        TransferTasks.Cancel(id);
        Assert.True(cts.IsCancellationRequested);
        TransferTasks.FinishCancelled(id);
        Assert.Equal(TransferTasks.State.Cancelled, Assert.Single(TransferTasks.Items).State);
        TransferTasks.Clear();
    }
}
