using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using NexShell.Diagnostics;

namespace NexShell.Terminal;

/// <summary>输入入队状态：严格区分「已入队」「容量拒绝」「已关闭」，禁止把入队当作已写出（D-NRP-14/NRP-R003）。</summary>
public enum InputEnqueueStatus
{
    Pending = 1,        // 已进入有界队列，尚未写入后端；不代表已写出，更不代表远端已执行
    RejectedFull = 2,   // 队列容量已满，明确拒绝，不静默丢弃、不截断
    RejectedClosed = 3, // 写入器已释放或参数非法
}

/// <summary>
/// 终端输入与 PTY 尺寸同步的后台串行写入器（WIN-BUG-026）。
/// 把 ShellStream.Write / stdin.Write / SendWindowChangeRequest 移出 WPF UI 线程，
/// 在网络抖动或通道背压时不冻结主窗口；同时严格保证按键/粘贴的 FIFO 顺序，并将高频 resize 合并为最新值。
///
/// NRP-2 整改（方案 B 局部重构，不整体重写）：
/// - NRP-R001：输入队列改为有界（条目数 + 字节数双上限），超限明确拒绝并上报，不静默丢弃、不静默截断；
/// - NRP-R002：resize 与输入写入交错调度，避免被长输入串饿死；仍使用单一 worker，不引入未经验证的并发 Channel 写入；
/// - NRP-R003：EnqueueInput 仅表示 Pending，附写入完成/失败观测；Unknown 不自动重发。
/// </summary>
public sealed class TerminalSerialWriter : IDisposable
{
    /// <summary>默认最大排队条目数（按键/粘贴分片）。</summary>
    public const int DefaultMaxQueuedItems = 4096;
    /// <summary>默认最大排队字节数（1 MiB）；远大于正常粘贴，仅在写持续背压时触发。</summary>
    public const long DefaultMaxQueuedBytes = 1024 * 1024;

    private readonly Action<byte[]> _writeBytes;
    private readonly Action<uint, uint> _sendResize;
    private readonly Action<Exception>? _onWriteError;
    private readonly Action<string>? _onInputRejected;
    private readonly SessionDiagnostics? _diagnostics;
    private readonly int _maxQueuedItems;
    private readonly long _maxQueuedBytes;

    private readonly object _queueLock = new();
    private readonly ConcurrentQueue<byte[]> _inputQueue = new();
    private long _queuedBytes;
    private long _queuedItems;
    private int _peakQueueDepth;
    private long _peakQueuedBytes;
    private int _rejectedFullCount;

    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _worker;
    private readonly TaskCompletionSource<bool> _workerExited =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _workerExitObserved;

    private readonly object _resizeLock = new();
    private bool _hasPendingResize;
    private uint _pendingCols;
    private uint _pendingRows;
    private int _resizeFlushing;
    private volatile bool _disposed;

    public TerminalSerialWriter(Action<byte[]> writeBytes, Action<uint, uint> sendResize,
        Action<Exception>? onWriteError = null, SessionDiagnostics? diagnostics = null,
        Action<string>? onInputRejected = null,
        int maxQueuedItems = DefaultMaxQueuedItems, long maxQueuedBytes = DefaultMaxQueuedBytes)
    {
        _writeBytes = writeBytes ?? throw new ArgumentNullException(nameof(writeBytes));
        _sendResize = sendResize ?? throw new ArgumentNullException(nameof(sendResize));
        _onWriteError = onWriteError;
        _diagnostics = diagnostics;
        _onInputRejected = onInputRejected;
        _maxQueuedItems = Math.Max(1, maxQueuedItems);
        _maxQueuedBytes = Math.Max(1, maxQueuedBytes);
        _diagnostics?.Increment(DiagnosticCounter.WorkerStarted);
        _worker = Task.Run(WorkerLoop);
    }

    /// <summary>当前队列条目数（近似值，仅用于诊断）；不改变队列语义。</summary>
    public int QueueDepth => _inputQueue.Count;
    public int PeakQueueDepth => Volatile.Read(ref _peakQueueDepth);
    public long QueuedBytes => Interlocked.Read(ref _queuedBytes);
    public long PeakQueuedBytes => Interlocked.Read(ref _peakQueuedBytes);
    public int RejectedFullCount => Volatile.Read(ref _rejectedFullCount);

    /// <summary>
    /// NRP-R010/R011：后台 worker 是否已确实退出（可验证的释放判定依据）。
    /// 注意：这不代表底层同步 I/O 已终止——SSH.NET 的 Write 不可取消，仅在本次写返回后 worker 才能收敛。
    /// </summary>
    public bool WorkerExited => Volatile.Read(ref _workerExitObserved) != 0;

    /// <summary>供后台线程/测试等待 worker 收敛；调用方不得在 WPF UI 线程同步阻塞等待。</summary>
    public Task<bool> WaitForWorkerExitAsync(int timeoutMs) => WaitForWorkerExitAsync(TimeSpan.FromMilliseconds(timeoutMs));

    public async Task<bool> WaitForWorkerExitAsync(TimeSpan timeout)
    {
        if (WorkerExited) return true;
        var completed = _workerExited.Task;
        if (timeout <= TimeSpan.Zero) return completed.IsCompleted;
        var winner = await Task.WhenAny(completed, Task.Delay(timeout)).ConfigureAwait(false);
        return winner == completed && completed.Result;
    }

    /// <summary>
    /// 入队一段输入。返回 true 仅表示进入有界队列（Pending），
    /// 不代表已写入后端、不代表远端已执行。容量满时明确返回 false 且不改动队列。
    /// </summary>
    public bool EnqueueInput(byte[] bytes) => EnqueueInput(bytes, out _);

    /// <summary>带状态输出的入队；供需要区分 Pending / 容量拒绝原因的调用方使用。</summary>
    public bool EnqueueInput(byte[] bytes, out InputEnqueueStatus status)
    {
        status = InputEnqueueStatus.RejectedClosed;
        if (_disposed || bytes == null || bytes.Length == 0) return false;

        bool rejectedFull;
        lock (_queueLock)
        {
            if (_disposed) return false;
            // 双上限：条目数或字节数任一超限即整段拒绝，绝不部分入队/静默截断（NRP-R001）。
            if (_queuedItems >= _maxQueuedItems || _queuedBytes + bytes.Length > _maxQueuedBytes)
            {
                rejectedFull = true;
                Interlocked.Increment(ref _rejectedFullCount);
                status = InputEnqueueStatus.RejectedFull;
                _diagnostics?.Increment(DiagnosticCounter.InputRejected);
                _diagnostics?.Increment(DiagnosticCounter.InputQueueRejectedFull);
                _diagnostics?.Record("input_queue_full",
                    "items=" + _queuedItems.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                    ";bytes=" + _queuedBytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            else
            {
                rejectedFull = false;
                _inputQueue.Enqueue(bytes);
                _queuedItems++;
                _queuedBytes += bytes.Length;
                ObserveQueueDepth();
                status = InputEnqueueStatus.Pending;
                _diagnostics?.Increment(DiagnosticCounter.InputEnqueued);
                _diagnostics?.Increment(DiagnosticCounter.InputBytes, bytes.Length);
                _diagnostics?.RecordDetailed("input_enqueued",
                    "bytes=" + bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
                ReleaseSignal();
            }
        }

        if (rejectedFull)
        {
            // 队列已满：明确上报，调用方据此给用户可感知反馈，而非误报「已发送」。
            try { _onInputRejected?.Invoke("终端输入队列已满，输入未发送（写入持续阻塞或流量过大）"); } catch { }
        }
        return !rejectedFull;
    }

    public bool EnqueueResize(uint cols, uint rows)
    {
        if (_disposed || cols == 0 || rows == 0) return false;
        lock (_resizeLock)
        {
            _pendingCols = cols;
            _pendingRows = rows;
            _hasPendingResize = true;
        }
        _diagnostics?.Increment(DiagnosticCounter.ResizeRequested);
        ReleaseSignal();
        return true;
    }

    private void ReleaseSignal()
    {
        if (_disposed) return;
        try { _signal.Release(); }
        catch (ObjectDisposedException) { }
    }

    private void ObserveQueueDepth()
    {
        // 调用方持有 _queueLock；此处只读队列与本地计数，峰值用 CAS 更新。
        var depth = _inputQueue.Count;
        while (true)
        {
            var peak = Volatile.Read(ref _peakQueueDepth);
            if (depth <= peak) break;
            if (Interlocked.CompareExchange(ref _peakQueueDepth, depth, peak) == peak) break;
        }
        var bytes = _queuedBytes;
        while (true)
        {
            var peak = Interlocked.Read(ref _peakQueuedBytes);
            if (bytes <= peak) break;
            if (Interlocked.CompareExchange(ref _peakQueuedBytes, bytes, peak) == peak) break;
        }
    }

    private async Task WorkerLoop()
    {
        var token = _cts.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await _signal.WaitAsync(token).ConfigureAwait(false);
                if (token.IsCancellationRequested) break;

                // NRP-R002：每轮先冲刷已合并的 resize，再写入输入，避免 resize 被长输入串饿死。
                FlushPendingResize(token);

                while (!token.IsCancellationRequested && TryDequeueInput(out var bytes))
                {
                    _diagnostics?.Increment(DiagnosticCounter.WriteStarted);
                    try
                    {
                        _writeBytes(bytes);
                        _diagnostics?.Increment(DiagnosticCounter.WriteCompleted);
                        _diagnostics?.RecordDetailed("write_completed",
                            "bytes=" + bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                    catch (Exception ex)
                    {
                        _diagnostics?.Increment(DiagnosticCounter.WriteFailed);
                        _diagnostics?.Record("write_failed", DiagnosticText.ExceptionSummary(ex));
                        // 写入失败明确上报；Unknown 不自动重发，交由上层决定（D-NRP-14）。
                        try { _onWriteError?.Invoke(ex); } catch { }
                    }

                    // 每写完一段就再检查 resize，使窗口变更尽快生效。
                    FlushPendingResize(token);
                }

                // drain 结束后再冲刷一次，覆盖 resize 与最后一段输入并发到达的情形。
                FlushPendingResize(token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // 防御：worker 意外异常也必须标记退出，避免 WaitForWorkerExitAsync 永久等待。
            _diagnostics?.Increment(DiagnosticCounter.WriteFailed);
            _diagnostics?.Record("writer_loop_faulted", DiagnosticText.ExceptionSummary(ex));
        }
        finally
        {
            _diagnostics?.Increment(DiagnosticCounter.WorkerExited);
            _diagnostics?.Record("writer_exited", "queue=" + _inputQueue.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            // NRP-R010：资源由 worker 独占释放，Dispose 只负责 Cancel+Release，消除双方对 CTS/Semaphore 的竞争。
            // 此时 worker 已停止使用 token 与 signal，Dispose 它们不会再产生 ObjectDisposedException 竞争。
            try { _signal.Dispose(); } catch { }
            try { _cts.Dispose(); } catch { }
            Volatile.Write(ref _workerExitObserved, 1);
            _workerExited.TrySetResult(true);
        }
    }

    private bool TryDequeueInput(out byte[] bytes)
    {
        lock (_queueLock)
        {
            if (!_inputQueue.TryDequeue(out bytes!))
            {
                bytes = Array.Empty<byte>();
                return false;
            }
            _queuedItems--;
            _queuedBytes -= bytes.Length;
            return true;
        }
    }

    private void FlushPendingResize(CancellationToken token)
    {
        if (token.IsCancellationRequested || _disposed) return;
        uint cols, rows;
        var doResize = false;
        lock (_resizeLock)
        {
            if (_hasPendingResize)
            {
                cols = _pendingCols;
                rows = _pendingRows;
                _hasPendingResize = false;
                doResize = true;
            }
            else
            {
                cols = rows = 0;
            }
        }
        if (!doResize || token.IsCancellationRequested) return;

        // 单一 worker 内不会并发；此处仅防御重入，保证窗口请求按顺序发送。
        if (Interlocked.Exchange(ref _resizeFlushing, 1) != 0) return;
        try
        {
            _sendResize(cols, rows);
            _diagnostics?.Increment(DiagnosticCounter.ResizeCompleted);
        }
        catch (Exception ex)
        {
            _diagnostics?.Increment(DiagnosticCounter.ResizeFailed);
            _diagnostics?.Record("resize_failed", DiagnosticText.ExceptionSummary(ex));
        }
        finally
        {
            Interlocked.Exchange(ref _resizeFlushing, 0);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _diagnostics?.Record("writer_dispose", "state=quarantined");
        // NRP-R010：此处只做逻辑取消 + 唤醒，不 Dispose CTS/Semaphore，也不 Join worker。
        // CTS/Semaphore 由 worker 在 finally 中独占释放；worker 退出状态经 WorkerExited/WaitForWorkerExitAsync 可判定。
        // 不在 UI 线程阻塞等待 worker（D-NRP-15）；若 worker 卡在不可取消的底层写，状态保持 Quarantined 而非 Released。
        try { _cts.Cancel(); } catch { }
        try { _signal.Release(); } catch (ObjectDisposedException) { } catch { }
    }
}
