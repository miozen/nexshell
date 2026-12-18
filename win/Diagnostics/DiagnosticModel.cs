using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace NexShell.Diagnostics;

/// <summary>后端类型（诊断关联用；不触碰业务逻辑）。</summary>
public enum DiagnosticBackend
{
    Unknown = 0,
    SshNet = 1,
    OpenSsh = 2,
    Local = 3,
}

/// <summary>输入来源分类；只记录类别，不记录任何输入内容。</summary>
public enum DiagnosticInputSource
{
    Unknown = 0,
    Xterm = 1,
    CommandBox = 2,
    CommandPanel = 3,
    Paste = 4,
}

/// <summary>固定名称的轻量计数器。新增计数只需追加枚举值，不改变现有行为。</summary>
public enum DiagnosticCounter
{
    InputEvents,
    InputBytes,
    InputEnqueued,
    InputRejected,
    InputInvalidEpoch,
    WorkerStarted,
    WorkerExited,
    WriteStarted,
    WriteCompleted,
    WriteFailed,
    WriteUnknown,
    ResizeRequested,
    ResizeCompleted,
    OutputReads,
    OutputReadBytes,
    OutputEnqueued,
    OutputBatches,
    OutputDroppedChunks,
    OutputDroppedBytes,
    OutputBridgePosts,
    OutputBridgeFailures,
    OutputPendingMessages,
    FrontendReceiveReports,
    FrontendParseReports,
    // 以下四项由用户主动生成快照时从 xterm.js 页面聚合采样，不经过消息总线。
    FrontendOutMessages,
    FrontendWriteCalls,
    FrontendParseCallbacks,
    FrontendBridgeFailures,
    FocusRestoreCalls,
    TabSwitchEvents,
    CommandSendEvents,
    InputTargetMismatchObservations,
    ConnectAttempts,
    ConnectFailures,
    ConnectPublished,
    SessionEpochAdvances,
    ConnectionAttemptIdChanges,
    PageEpochAdvances,
    PageReadyEvents,
    BridgeExceptions,
    WebViewInitStarted,
    WebViewInitFailures,
    WebView2ProcessFailedEvents,
    RendererUnresponsiveEvents,
    DisconnectCalls,
    DisposeCalls,
    StaleCallbackObservations,
    ReadPumpStarted,
    ReadPumpExited,
    // NRP-2：有界队列拒绝、resize 失败与输出失同步上报（仅计数，不记录正文）。
    InputQueueRejectedFull,
    ResizeFailed,
    OutputDesyncReported,
}

/// <summary>单条诊断事件。Detail 只能包含脱敏后的类别/原因，不得含命令、凭据或终端正文。</summary>
public sealed record DiagnosticEvent(
    long Sequence,
    long MonoTimestamp,
    string Type,
    string SessionId,
    int SessionEpoch,
    int ConnectionAttemptId,
    int PageEpoch,
    DiagnosticBackend Backend,
    string Detail);

/// <summary>固定容量事件环：容量外事件直接丢弃，永不无界增长。</summary>
public sealed class DiagnosticRingBuffer
{
    private readonly DiagnosticEvent?[] _items;
    private readonly object _lock = new();
    private int _next;
    private int _count;

    public DiagnosticRingBuffer(int capacity = 256)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        _items = new DiagnosticEvent?[capacity];
    }

    public int Capacity => _items.Length;

    public int Count
    {
        get { lock (_lock) return _count; }
    }

    public void Add(DiagnosticEvent item)
    {
        lock (_lock)
        {
            _items[_next] = item;
            _next = (_next + 1) % _items.Length;
            if (_count < _items.Length) _count++;
        }
    }

    /// <summary>按发生顺序返回当前保留的事件快照。</summary>
    public DiagnosticEvent[] Snapshot()
    {
        lock (_lock)
        {
            var result = new DiagnosticEvent[_count];
            var start = (_next - _count + _items.Length) % _items.Length;
            for (var i = 0; i < _count; i++)
                result[i] = _items[(start + i) % _items.Length]!;
            return result;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            Array.Clear(_items, 0, _items.Length);
            _next = 0;
            _count = 0;
        }
    }
}

/// <summary>单调时钟：用于耗时与事件顺序；墙上时间只用于人工阅读和跨日志关联。</summary>
public static class DiagnosticClock
{
    public static long Now() => Stopwatch.GetTimestamp();

    public static double ElapsedMilliseconds(long startTimestamp, long endTimestamp)
    {
        var ticks = endTimestamp - startTimestamp;
        if (ticks <= 0) return 0;
        return ticks * 1000.0 / Stopwatch.Frequency;
    }
}

/// <summary>
/// 诊断文本脱敏：异常消息 / WebView2 故障说明等第三方文本必须先经过这里。
/// 无法证明安全的内容一律截断并以占位符替换；业务侧仍然禁止记录命令与终端正文。
/// </summary>
public static class DiagnosticText
{
    private const int MaxLength = 160;

    public static string Sanitize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var s = text.Replace("\r", " ").Replace("\n", " ");
        s = Regex.Replace(s, @"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+", "<principal>");
        s = Regex.Replace(s, @"\b(?:\d{1,3}\.){3}\d{1,3}\b", "<ip>");
        s = Regex.Replace(s, @"(?:[A-Za-z]:\\[^\s""]+|\\\\[^\s""]+|/(?:home|root|Users|tmp|var|etc)/[^\s""]+)", "<path>");
        s = Regex.Replace(s, "\"(?:[^\"\\\\]|\\\\.)*\"", "<redacted>");
        s = Regex.Replace(s, "'(?:[^'\\\\]|\\\\.)*'", "<redacted>");
        s = Regex.Replace(s, @"\b[A-Za-z0-9+/=_-]{16,}\b", "<token>");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length <= MaxLength ? s : s[..MaxLength] + "...";
    }

    /// <summary>只记录异常类型名与经脱敏的短消息；调用方不得直接把 ex.ToString() 写入诊断。</summary>
    public static string ExceptionSummary(Exception? ex)
    {
        if (ex == null) return string.Empty;
        return ex.GetType().Name + ": " + Sanitize(ex.Message);
    }
}
