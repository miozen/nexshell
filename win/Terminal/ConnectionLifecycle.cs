using System;
using System.Threading;

namespace NexShell.Terminal;

/// <summary>一次连接尝试的代次凭据；后台建连必须凭它校验结果是否还属于当前会话。</summary>
public readonly record struct ConnectionAttempt(int Epoch, CancellationToken Token);

/// <summary>会话在连接期间被关闭/重建：供 UI 层静默跳过「连接失败」提示，不当作认证或网络故障。</summary>
public sealed class ConnectionSupersededException : OperationCanceledException
{
    public ConnectionSupersededException() : base("会话已在连接期间关闭或重建") { }
}

/// <summary>
/// 会话连接生命周期闸门（S1：连接中关闭标签竞态）：
/// ConnectAsync 的后台建连不持有 UI 生命周期锁，Dispose/Disconnect 可以在 await 期间发生；
/// 旧建连结果若回填字段并启动读泵，会让已关闭的标签「复活」并留下悬挂 SSH 连接与后台线程。
/// 本类用「代次 + 取消令牌 + 已释放标志」把在途尝试标记为失效，并提供 SyncRoot
/// 供「发布资源」与「拆除资源」互斥，保证二者不交错。
/// </summary>
public sealed class ConnectionLifecycle
{
    private readonly object _syncRoot = new();
    private CancellationTokenSource? _cts;
    private int _epoch;
    private bool _disposed;

    /// <summary>发布/拆除会话资源时必须持有的互斥锁（调用方不得在锁内触发事件回调）。</summary>
    public object SyncRoot => _syncRoot;

    /// <summary>当前代次（只读，供诊断关联；不改变代次语义）。</summary>
    public int Epoch
    {
        get { lock (_syncRoot) return _epoch; }
    }

    /// <summary>开始一次新的连接尝试；已释放的会话不允许再发起连接。</summary>
    public ConnectionAttempt Begin()
    {
        lock (_syncRoot)
        {
            if (_disposed) throw new ObjectDisposedException("TerminalSession");
            CancelCurrentLocked();      // 并发的旧尝试一律作废，最后一次尝试获胜
            _cts = new CancellationTokenSource();
            _epoch++;
            return new ConnectionAttempt(_epoch, _cts.Token);
        }
    }

    public bool IsCurrent(int epoch)
    {
        lock (_syncRoot)
            return !_disposed && _epoch == epoch && _cts != null && !_cts.IsCancellationRequested;
    }

    /// <summary>后台建连关键节点调用：会话已被关闭/重建则立刻中止，不发布任何资源。</summary>
    public void ThrowIfStale(int epoch)
    {
        if (!IsCurrent(epoch)) throw new ConnectionSupersededException();
    }

    /// <summary>断开/重连时使当前在途尝试失效。</summary>
    public void Invalidate()
    {
        lock (_syncRoot)
        {
            _epoch++;
            CancelCurrentLocked();
        }
    }

    public void Dispose()
    {
        lock (_syncRoot)
        {
            _disposed = true;
            _epoch++;
            CancelCurrentLocked();
        }
    }

    // 必须在 SyncRoot 内调用。
    private void CancelCurrentLocked()
    {
        var cts = _cts;
        _cts = null;
        if (cts == null) return;
        try { cts.Cancel(); } catch { }
        try { cts.Dispose(); } catch { }
    }
}
