using System;
using System.Collections.Generic;
using System.Threading;

namespace NexShell.Diagnostics;

/// <summary>
/// 单个会话的轻量诊断状态：固定名称计数器 + 固定容量事件环 + 关联标识。
/// 所有方法都必须轻量且不抛异常到业务链路；不记录任何命令、凭据或终端正文。
/// </summary>
public sealed class SessionDiagnostics
{
    private static readonly string[] CounterNames = Enum.GetNames<DiagnosticCounter>();
    private readonly long[] _counters = new long[CounterNames.Length];
    private readonly DiagnosticRingBuffer _events;
    private long _eventSequence;
    private int _sessionEpoch;
    private int _connectionAttemptId;
    private int _pageEpoch;
    private int _backend;
    private volatile bool _detailedEventsEnabled;
    private long _lastActivity;
    private long _lastNetworkActivity;

    public string SessionId { get; }
    public int EventCapacity => _events.Capacity;

    /// <summary>WebView2 Runtime 版本，仅由 InitAsync 读取后写入；SDK 版本不得冒充 Runtime。</summary>
    public string BrowserVersion { get; set; } = "未读取";

    /// <summary>当前可观测生命周期状态（Active/Closing/Quarantined/Released/Unknown）。</summary>
    public string LifecycleState { get; set; } = "Unknown";

    /// <summary>输入队列深度/峰值，由 TerminalSession 在快照时从 SerialWriter 采样。</summary>
    public long InputQueueDepth { get; set; }
    public long InputQueuePeak { get; set; }
    public long OutputQueuedBytes { get; set; }
    public long OutputPeakBytes { get; set; }
    public long OutputDroppedBytes { get; set; }

    public SessionDiagnostics(string sessionId, int eventCapacity = 256)
    {
        SessionId = string.IsNullOrEmpty(sessionId) ? Guid.NewGuid().ToString("N") : sessionId;
        _events = new DiagnosticRingBuffer(eventCapacity);
        _lastActivity = DiagnosticClock.Now();
        _lastNetworkActivity = _lastActivity;
    }

    public void SetDetailedEvents(bool enabled) => _detailedEventsEnabled = enabled;
    public bool DetailedEventsEnabled => _detailedEventsEnabled;

    /// <summary>
    /// NRP-R007：记录一次真实网络读写活动（读泵收到字节 / 写入成功），用于半开诊断判定。
    /// 仅更新单调时间戳并计数，不参与连接状态机、不触发任何动作。
    /// </summary>
    public void ObserveNetworkActivity() => ObserveNetworkActivityAt(DiagnosticClock.Now());

    /// <summary>
    /// 以显式单调时间戳记录一次网络活动。生产路径请用无参的 ObserveNetworkActivity()。
    /// 供需要确定性时间基准的调用方/测试注入历史时间戳；仅更新时间戳并计数，无副作用。
    /// </summary>
    internal void ObserveNetworkActivityAt(long timestamp)
    {
        Interlocked.Exchange(ref _lastNetworkActivity, timestamp);
        Increment(DiagnosticCounter.NetworkActivityObservations);
    }

    public long LastNetworkActivityTimestamp => Interlocked.Read(ref _lastNetworkActivity);

    public long Increment(DiagnosticCounter counter, long delta = 1)
    {
        var index = (int)counter;
        if (index < 0 || index >= _counters.Length) return 0;
        return Interlocked.Add(ref _counters[index], delta);
    }

    public long Get(DiagnosticCounter counter)
    {
        var index = (int)counter;
        if (index < 0 || index >= _counters.Length) return 0;
        return Interlocked.Read(ref _counters[index]);
    }

    /// <summary>记录峰值；使用 CAS 保证多线程下不会回退。</summary>
    public void ObserveMax(DiagnosticCounter counter, long value)
    {
        var index = (int)counter;
        if (index < 0 || index >= _counters.Length) return;
        while (true)
        {
            var current = Interlocked.Read(ref _counters[index]);
            if (value <= current) return;
            if (Interlocked.CompareExchange(ref _counters[index], value, current) == current) return;
        }
    }

    public void SetConnectionAttempt(int attemptId)
    {
        if (attemptId == Interlocked.Exchange(ref _connectionAttemptId, attemptId)) return;
        Increment(DiagnosticCounter.ConnectionAttemptIdChanges);
        Record("connection_attempt", "id=" + attemptId.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    public int CurrentConnectionAttemptId => Volatile.Read(ref _connectionAttemptId);

    public void SetBackend(DiagnosticBackend backend)
    {
        Interlocked.Exchange(ref _backend, (int)backend);
    }

    public DiagnosticBackend Backend => (DiagnosticBackend)Volatile.Read(ref _backend);

    /// <summary>连接成功发布后推进会话代次；仅用于诊断关联，不改变连接状态机。</summary>
    public void AdvanceSessionEpoch()
    {
        var epoch = Interlocked.Increment(ref _sessionEpoch);
        Increment(DiagnosticCounter.SessionEpochAdvances);
        Record("session_epoch", "epoch=" + epoch.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    public int CurrentSessionEpoch => Volatile.Read(ref _sessionEpoch);

    /// <summary>页面 ready 后推进页面代次；不参与 ACK 或消息调度。</summary>
    public void AdvancePageEpoch()
    {
        var epoch = Interlocked.Increment(ref _pageEpoch);
        Increment(DiagnosticCounter.PageEpochAdvances);
        Increment(DiagnosticCounter.PageReadyEvents);
        Record("page_epoch", "epoch=" + epoch.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    public int CurrentPageEpoch => Volatile.Read(ref _pageEpoch);

    /// <summary>记录重要状态变化；detail 必须已脱敏且不含正文。</summary>
    public void Record(string type, string detail = "")
    {
        try
        {
            var seq = Interlocked.Increment(ref _eventSequence);
            var now = DiagnosticClock.Now();
            Interlocked.Exchange(ref _lastActivity, now);
            _events.Add(new DiagnosticEvent(
                seq, now, type ?? "unknown", SessionId,
                Volatile.Read(ref _sessionEpoch), Volatile.Read(ref _connectionAttemptId),
                Volatile.Read(ref _pageEpoch), Backend, DiagnosticText.Sanitize(detail)));
        }
        catch { /* 诊断失败不能影响业务 */ }
    }

    /// <summary>高频事件的详细记录：默认关闭，仅临时诊断时启用。</summary>
    public void RecordDetailed(string type, string detail = "")
    {
        if (_detailedEventsEnabled) Record(type, detail);
    }

    public long LastActivityTimestamp => Interlocked.Read(ref _lastActivity);

    /// <summary>
    /// 生成快照。halfOpenIdleThresholdMs &gt; 0 时按该阈值计算半开诊断状态；
    /// 默认 0（阈值未定/依赖 NRP-1B 基线）时保持 Unknown，绝不预设"多久算半开"的结论。
    /// </summary>
    public SessionDiagnosticSnapshot CreateSnapshot(bool connected, double halfOpenIdleThresholdMs = 0)
    {
        var counters = new Dictionary<string, long>(StringComparer.Ordinal);
        for (var i = 0; i < CounterNames.Length; i++)
            counters[CounterNames[i]] = Interlocked.Read(ref _counters[i]);

        var now = DiagnosticClock.Now();
        var lastNet = Interlocked.Read(ref _lastNetworkActivity);
        var idleMs = lastNet > 0 ? DiagnosticClock.ElapsedMilliseconds(lastNet, now) : 0;
        var halfOpen = HalfOpenDetector.Evaluate(lastNet, now, halfOpenIdleThresholdMs, connected);

        return new SessionDiagnosticSnapshot
        {
            NetworkIdleMilliseconds = idleMs,
            HalfOpenStatus = halfOpen.ToString(),
            SessionId = SessionId,
            SessionEpoch = CurrentSessionEpoch,
            ConnectionAttemptId = CurrentConnectionAttemptId,
            PageEpoch = CurrentPageEpoch,
            Backend = Backend.ToString(),
            Connected = connected,
            LifecycleState = LifecycleState,
            BrowserVersion = BrowserVersion,
            InputQueueDepth = InputQueueDepth,
            InputQueuePeak = InputQueuePeak,
            OutputQueuedBytes = OutputQueuedBytes,
            OutputPeakBytes = OutputPeakBytes,
            OutputDroppedBytes = OutputDroppedBytes,
            Counters = counters,
            RecentEvents = _events.Snapshot(),
            LastActivityMonoTimestamp = LastActivityTimestamp,
        };
    }
}
