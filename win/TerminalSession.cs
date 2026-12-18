using System.Windows;
using System.Windows.Threading;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using NexShell.Diagnostics;
using NexShell.Logging;
using NexShell.Proxy;
using NexShell.Store;
using NexShell.Terminal;
using Renci.SshNet;

namespace NexShell;

/// <summary>
/// 一个终端会话 = 一个独立 WebView2(内嵌 xterm) + 一条独立 SSH.NET ShellStream。
///
/// 多会话 tab 的实现方式：MainWindow 为每个 tab 实例化一份本类，各自持有独立的
/// WebView2 与 SSH 连接。SSH↔xterm 的桥逻辑（P1 单会话时写好）在这里原样复用，
/// 只是从「窗口单例」变成「每会话一份」，因此无需任何会话路由字段。
///
/// 消息协议（与单会话一致，另加 title）：
///   JS → C#:  {"t":"in","d":...} | {"t":"resize","cols","rows"} | {"t":"title","d":...} | {"t":"ready"}
///   C# → JS:  {"t":"out","d":"<base64(UTF-8)>"} | {"t":"status","d":...}
/// </summary>
public sealed class TerminalSession : IDisposable
{
    /// <summary>会话实例唯一稳定 ID（命令面板目标锁定，不随标签顺序或关闭漂移）。</summary>
    public string SessionId { get; } = Guid.NewGuid().ToString("N");

    private static void ExtractIncompleteANSI(string text, out string complete, out string incomplete)
    {
        int maxLookback = Math.Min(text.Length, 2048);
        for (int i = text.Length - 1; i >= text.Length - maxLookback; i--)
        {
            if (text[i] == '\x1B')
            {
                if (i + 1 >= text.Length) { complete = text.Substring(0, i); incomplete = text.Substring(i); return; }
                char next = text[i+1];
                if (next == '[')
                {
                    bool isComplete = false;
                    for (int j = i + 2; j < text.Length; j++)
                    {
                        if (text[j] >= 0x40 && text[j] <= 0x7E) { isComplete = true; break; }
                    }
                    if (!isComplete) { complete = text.Substring(0, i); incomplete = text.Substring(i); return; }
                }
                else if (next == ']')
                {
                    bool isComplete = false;
                    for (int j = i + 2; j < text.Length; j++)
                    {
                        if (text[j] == 0x07) { isComplete = true; break; }
                        if (text[j] == '\x1B' && j + 1 < text.Length && text[j+1] == '\\') { isComplete = true; break; }
                    }
                    if (!isComplete) { complete = text.Substring(0, i); incomplete = text.Substring(i); return; }
                }
                else if (next == '(' || next == ')')
                {
                    if (i + 2 >= text.Length) { complete = text.Substring(0, i); incomplete = text.Substring(i); return; }
                }
                break;
            }
        }
        complete = text;
        incomplete = "";
    }
    /// <summary>本会话独占的 WebView2 控件，放进对应 TabItem 的内容区。
    /// DefaultBackgroundColor 跟配色方案走，避免页面未铺满时露出系统黑底（半截黑屏）。</summary>
    public WebView2 View { get; } = CreateView();

    private static WebView2 CreateView()
    {
        var v = new WebView2
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
            VerticalAlignment = System.Windows.VerticalAlignment.Stretch,
            // 与 TermSchemes.pix-dark 默认底一致；ApplyTermScheme 会再改
            DefaultBackgroundColor = HexToDrawingColor("#002945"),
        };
        // SizeChanged → pixFit 在实例构造函数里挂（CreateView 是 static）
        return v;
    }


    private void WireTerminalView()
    {
        View.SizeChanged -= OnViewSizeChanged;
        View.SizeChanged += OnViewSizeChanged;
    }

    private void OnViewSizeChanged(object sender, SizeChangedEventArgs e) => SchedulePixFit();

    /// <summary>WebView2 SizeChanged 防抖 fit：合并 80ms 内多次，拖坞期间全跳（MainWindow.SuppressTerminalFit）。</summary>
    private void SchedulePixFit()
    {
        if (System.Windows.Application.Current.MainWindow is MainWindow mw && mw.SuppressTerminalFit) return;
        if (View?.CoreWebView2 == null) return;
        _fitTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _fitTimer.Tick -= FitTimer_Tick;
        _fitTimer.Tick += FitTimer_Tick;
        _fitTimer.Stop();
        _fitTimer.Start();
    }

    private void FitTimer_Tick(object? sender, EventArgs e)
    {
        _fitTimer?.Stop();
        if (System.Windows.Application.Current.MainWindow is MainWindow mw && mw.SuppressTerminalFit) return;
        try
        {
            _ = View.CoreWebView2?.ExecuteScriptAsync("try{window.pixFit&&window.pixFit()}catch(e){}");
        }
        catch { /* ignore */ }
    }

    private static System.Drawing.Color HexToDrawingColor(string hex)
    {
        try
        {
            var s = (hex ?? "").Trim();
            if (s.StartsWith("#")) s = s[1..];
            if (s.Length < 6) return System.Drawing.Color.FromArgb(255, 0x00, 0x29, 0x45);
            var n = Convert.ToInt32(s[..6], 16);
            return System.Drawing.Color.FromArgb(255, (n >> 16) & 255, (n >> 8) & 255, n & 255);
        }
        catch
        {
            return System.Drawing.Color.FromArgb(255, 0x00, 0x29, 0x45);
        }
    }

    /// <summary>
    /// 远端 OSC 标题（shell 报的 <c>root@ubuntu24: ~</c>）。
    /// 只给 tooltip / 独立窗标题用，**绝不**写到标签头。
    /// </summary>
    public string Title { get; private set; }

    /// <summary>
    /// 标签栏显示名：用户在连接管理器设的名字（<see cref="HostEntry.Display"/>）。
    /// 对齐 mac <c>TermSession.tabTitle</c> —— 远端 OSC 再怎么改也不许盖掉用户命名。
    /// </summary>
    public string TabTitle
    {
        get
        {
            var name = SourceHost?.Display?.Trim();
            if (!string.IsNullOrEmpty(name)) return name!;
            // 兜底：无 SourceHost 时剥 user@ / : ~ 再显示，避免标签变成系统提示符
            var t = Title ?? "";
            var at = t.IndexOf('@');
            if (at >= 0 && at + 1 < t.Length) t = t[(at + 1)..];
            var colon = t.IndexOf(':');
            if (colon >= 0) t = t[..colon];
            t = t.Trim();
            return string.IsNullOrEmpty(t) ? (Title ?? "会话") : t;
        }
    }

    public bool Connected => _connected;

    /// <summary>
    /// 底层连接已不可用、但读泵尚未收尾时，主动把会话同步为断开。
    /// 否则 UI 仍显示「已连接」，命令框会接受输入却写不进去，ExecAsync 也会静默返回空串。
    /// </summary>
    private void MarkSessionUnavailable(string reason)
    {
        bool notify;
        lock (_lifecycle.SyncRoot)
        {
            if (!_connected)
            {
                _diagnostics.Increment(DiagnosticCounter.StaleCallbackObservations);
                _diagnostics.Record("stale_unavailable_signal", "reason=suppressed");
                return;
            }
            _connected = false;
            _diagnostics.LifecycleState = "Quarantined";
            notify = true;
        }
        Log.Warn($"会话底层连接不可用（{reason}），已同步为断开", "ssh");
        if (!notify) return;
        try
        {
            View.Dispatcher.BeginInvoke(new Action(() =>
            {
                SetStatus("连接已关闭");
                try { ConnectedChanged?.Invoke(this, false); } catch { }
            }));
        }
        catch { /* 窗口销毁时忽略 */ }
    }

    /// <summary>
    /// NRP-R004：输出缓冲丢弃导致终端状态不再可信时，明确上报失同步。
    /// 只改变可感知状态与诊断，不自动发送 clear/reset 等任何 Shell 命令（D-NRP-16）。
    /// </summary>
    private void ReportTerminalDesync(int droppedBytes)
    {
        if (Interlocked.Exchange(ref _terminalDesynced, 1) == 0)
        {
            _diagnostics.LifecycleState = "Desynchronized";
            Log.Warn($"终端输出发生丢弃（{droppedBytes} 字节），屏幕状态可能与远端失同步", "ssh");
        }
        _diagnostics.Increment(DiagnosticCounter.OutputDesyncReported);
        try
        {
            View.Dispatcher.BeginInvoke(new Action(() =>
            {
                try { SetStatus("终端输出过载：显示可能失同步"); } catch { }
            }));
        }
        catch { /* 窗口销毁时忽略 */ }
    }

    /// <summary>NRP-R001/R003：输入被有界队列明确拒绝时，给用户可感知反馈，不误报「已发送」。</summary>
    private void ReportInputRejected(string reason)
    {
        _diagnostics.Record("input_rejected", reason);
        try
        {
            View.Dispatcher.BeginInvoke(new Action(() =>
            {
                try { SetStatus(reason); } catch { }
            }));
        }
        catch { /* 窗口销毁时忽略 */ }
    }

    /// <summary>
    /// NRP-R010/R011：在后台等待 serial writer 的 worker 收敛，仅记录可验证的释放诊断。
    /// 不阻塞 UI；超时（例如卡在 SSH.NET 不可取消的同步写）则明确记录未收敛，保持 Quarantined，绝不标 Released。
    /// </summary>
    private void ObserveWriterRelease(TerminalSerialWriter writer)
    {
        _ = Task.Run(async () =>
        {
            var converged = await writer.WaitForWorkerExitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            if (converged && writer.WorkerExited)
            {
                _diagnostics.Record("writer_released", "state=worker_exited");
            }
            else
            {
                _diagnostics.Record("writer_release_pending", "state=quarantined;reason=worker_not_exited");
                Log.Warn("终端写入 worker 未在 5 秒内退出（可能卡在不可取消的底层写），会话保持隔离状态", "ssh");
            }
        });
    }

    /// <summary>远端 OSC 标题变化。标签头**不**订阅此事件（用 TabTitle）。</summary>
    public event Action<TerminalSession>? TitleChanged;

    /// <summary>状态变化 → 若为当前活动 tab，MainWindow 显示到状态栏。</summary>
    public event Action<TerminalSession, string>? StatusChanged;

    /// <summary>连接状态变化（连上/断开）→ MainWindow 清 SFTP/系统信息等侧栏。</summary>
    public event Action<TerminalSession, bool>? ConnectedChanged;

    private readonly string _htmlPath;

    // ---- 以下为单会话桥逻辑的实例化字段（与 P1 完全一致，仅从窗口移入会话）----
    private SshClient? _ssh;
    private ShellStream? _shell;
    /// <summary>本机 shell 进程（ConnectionType=300）；与 _ssh/_shell 互斥。</summary>
    private Process? _localProc;
    private Stream? _localStdin;
    /// <summary>FIDO2 硬件密钥会话的 OpenSSH 子进程（ssh.exe）；与 _ssh/_shell/_localProc 互斥。
    /// SSH.NET 不支持 sk-* 密钥，检测到 FIDO2 私钥时整个会话走系统 OpenSSH 客户端。</summary>
    private Process? _ossProc;
    private Stream? _ossStdin;
    private volatile bool _isOpenSSH;
    private Thread? _readThread;
    // SizeChanged → pixFit 防抖（拖坞/resize 风暴）；MainWindow.SuppressTerminalFit 时全跳
    private DispatcherTimer? _fitTimer;
    private uint _cols = 80;
    private uint _rows = 24;
    // NRP-R004：输出丢弃导致终端失同步的可感知状态（仅观测+上报，不改渲染调度）。
    private int _terminalDesynced;
    private volatile bool _connected;
    private volatile bool _isLocal;
    // S1：连接中关闭标签竞态——后台建连与断开/释放之间的代次闸门。
    private readonly ConnectionLifecycle _lifecycle = new();
    // NRP-1：本会话独立诊断状态。仅观测，不参与连接、输入、输出或恢复决策。
    private readonly SessionDiagnostics _diagnostics;
    private long _lastFrontendOutMessages;
    private long _lastFrontendWriteCalls;
    private long _lastFrontendParseCallbacks;
    private long _lastFrontendBridgeFailures;
    private static readonly bool VerboseDiagnosticsEnabled = string.Equals(
        Environment.GetEnvironmentVariable("NEXSHELL_DIAGNOSTICS_VERBOSE"), "1", StringComparison.Ordinal);
    // ExecAsync 会话级断开取消源：每次并发执行各自创建 LinkedCTS，避免 3s PollMonitor 取消在途 SFTP/工具命令。
    private CancellationTokenSource? _sessionDisconnectCts;
    private TerminalOutputBatcher? _outputBatcher;
    private TerminalSerialWriter? _serialWriter;

    /// <summary>终端语义高亮开关（对齐 mac AppDelegate.highlightEnabled）。默认开。</summary>
    public static bool HighlightEnabled { get; set; } = true;

    // 记录本会话的连接凭据，供 SFTP 面板复用同一主机+密码（另建独立连接）。
    private string _host = "";
    private int _port = 22;
    private string _user = "";
    private string _pass = "";
    private string? _keyPath;
    private ProxyConfig? _proxy;
    internal bool HasConfiguredProxy => _proxy != null;

    // ---------------------------------------------------------------------
    // 会话输出缓冲：只做简单的滚动字符窗口，不逐字节还原终端渲染语义
    // （复杂转义序列/alt-screen 不特殊处理），够"看最近输出"够用即可。
    // ---------------------------------------------------------------------
    private readonly object _outputBufLock = new();
    private readonly StringBuilder _outputBuffer = new();
    private const int OutputBufferCap = 500_000; // ~500KB

    // JS 页 ready 前 C#→JS 消息会丢（PostWebMessage 无人听）。
    // 队列暂存 payload，ready 后按序冲刷；theme 另有 _pendingSchemeJson 兜底。
    private volatile bool _jsReady;
    private volatile bool _pendingFocus;
    private readonly object _pendingMsgLock = new();
    private readonly List<string> _pendingMsgs = new();
    private const int PendingMsgCap = 500;
    /// <summary>InitAsync 等待 JS ready；超时/失败则连接前就能明确报错，避免黑屏假成功。</summary>
    private TaskCompletionSource<bool>? _readyTcs;
    private const int ReadyTimeoutMs = 10_000;
    /// <summary>
    /// NRP-R007：半开"疑似"诊断参考阈值（90 秒），仅在用户生成快照时供参考。
    /// 不是"判定半开"的结论——真实阈值依赖 NRP-1B 实测基线，且本判定不触发断连/重连/命令。
    /// </summary>
    private const double HalfOpenDiagnosticIdleMs = 90_000;

    private void AppendOutputBuffer(string text)
    {
        lock (_outputBufLock)
        {
            _outputBuffer.Append(text);
            if (_outputBuffer.Length > OutputBufferCap)
                _outputBuffer.Remove(0, _outputBuffer.Length - OutputBufferCap);
        }
    }

    /// <summary>读取最近 N 行输出（&lt;=0 使用默认 200）。</summary>
    public string GetRecentOutput(int lines)
    {
        string snapshot;
        lock (_outputBufLock) snapshot = _outputBuffer.ToString();
        var n = lines > 0 ? lines : 200;
        var rows = snapshot.Split('\n');
        var start = Math.Max(0, rows.Length - n);
        return string.Join("\n", rows[start..]);
    }

    /// <summary>会话主机名（SFTP 面板显示用）。</summary>
    public string HostName => _host;
    /// <summary>会话端口。</summary>
    public int HostPort() => _port;
    /// <summary>会话用户名。</summary>
    public string HostUser() => _user;
    /// <summary>会话私钥路径。</summary>
    public string? HostKeyPath() => _keyPath;

    /// <summary>发起本会话连接时使用的主机条目（供自定义加速/重连/监控 IP 复用）。</summary>
    public HostEntry? SourceHost { get; set; }

    /// <summary>本会话连接密码（重连时复用；不做其它用途）。</summary>
    public string? Password => _pass;


    public TerminalSession(string label, string htmlPath)
    {
        View = CreateView();
        View.Visibility = System.Windows.Visibility.Collapsed; // 默认隐藏，切到此 tab 时由 OnTabSelectionChanged 亮起
        WireTerminalView();
        Title = label;
        _htmlPath = htmlPath;
        _diagnostics = new SessionDiagnostics(SessionId);
        _diagnostics.SetDetailedEvents(VerboseDiagnosticsEnabled);
        _diagnostics.Record("session_created");
    }

    /// <summary>NRP-1：生成包含全部会话关联标识与聚合计数的本地快照。</summary>
    public SessionDiagnosticSnapshot CreateDiagnosticSnapshot()
    {
        _diagnostics.InputQueueDepth = _serialWriter?.QueueDepth ?? 0;
        _diagnostics.InputQueuePeak = Math.Max(_diagnostics.InputQueuePeak, _serialWriter?.PeakQueueDepth ?? 0);
        _diagnostics.OutputQueuedBytes = _outputBatcher?.QueuedBytes ?? 0;
        _diagnostics.OutputPeakBytes = Math.Max(_diagnostics.OutputPeakBytes, _outputBatcher?.PeakQueuedBytes ?? 0);
        _diagnostics.OutputDroppedBytes = _outputBatcher?.DroppedBytes ?? 0;
        return _diagnostics.CreateSnapshot(_connected, HalfOpenDiagnosticIdleMs);
    }

    /// <summary>NRP-1：用户主动取快照时读取 xterm.js 聚合计数；不传输正文，不参与输出调度。</summary>
    public async Task CollectFrontendDiagnosticsAsync()
    {
        try
        {
            var core = View.CoreWebView2;
            if (core == null) return;
            var script = "(()=>{try{return window.pixDiagSnapshot?window.pixDiagSnapshot():null}catch(e){return null}})()";
            var json = await core.ExecuteScriptAsync(script).ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(json) || json == "null") return;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            ApplyCumulative(DiagnosticCounter.FrontendOutMessages, ReadDiagnosticCount(root, "out"), ref _lastFrontendOutMessages);
            ApplyCumulative(DiagnosticCounter.FrontendWriteCalls, ReadDiagnosticCount(root, "writes"), ref _lastFrontendWriteCalls);
            ApplyCumulative(DiagnosticCounter.FrontendParseCallbacks, ReadDiagnosticCount(root, "parsed"), ref _lastFrontendParseCallbacks);
            ApplyCumulative(DiagnosticCounter.FrontendBridgeFailures, ReadDiagnosticCount(root, "failed"), ref _lastFrontendBridgeFailures);
        }
        catch
        {
            _diagnostics.Increment(DiagnosticCounter.FrontendBridgeFailures);
        }
    }

    private void ApplyCumulative(DiagnosticCounter counter, long reported, ref long last)
    {
        if (reported < last)
        {
            _diagnostics.Record("frontend_counter_reset", "counter=" + counter);
            last = reported;
            return;
        }
        var delta = reported - last;
        if (delta > 0) _diagnostics.Increment(counter, delta);
        last = reported;
    }

    private static long ReadDiagnosticCount(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return 0;
        if (!value.TryGetInt64(out var n) || n <= 0) return 0;
        return Math.Min(n, int.MaxValue);
    }

    internal void ObserveTabSwitch() => _diagnostics.Increment(DiagnosticCounter.TabSwitchEvents);

    internal void ObserveCommandSend(bool queued)
    {
        _diagnostics.Increment(DiagnosticCounter.CommandSendEvents);
        _diagnostics.Record("command_send", queued ? "result=queued" : "result=rejected");
    }

    internal void ObserveInputTargetMismatch()
    {
        _diagnostics.Increment(DiagnosticCounter.InputTargetMismatchObservations);
        _diagnostics.Record("input_target_mismatch", "active_session_mismatch");
    }

    internal bool IsActiveDiagnosticTarget() =>
        System.Windows.Application.Current.MainWindow is MainWindow mw && mw.IsActiveSessionDiagnostic(this);

    private void BeginConnectionDiagnostics(ConnectionAttempt attempt, DiagnosticBackend backend)
    {
        _diagnostics.SetConnectionAttempt(attempt.Epoch);
        _diagnostics.SetBackend(backend);
        _diagnostics.Increment(DiagnosticCounter.ConnectAttempts);
        _diagnostics.LifecycleState = "Active";
        _diagnostics.Record("connect_begin", "backend=" + backend.ToString());
    }

    private void FinishConnectionDiagnostics()
    {
        _diagnostics.AdvanceSessionEpoch();
        _diagnostics.Increment(DiagnosticCounter.ConnectPublished);
        _diagnostics.LifecycleState = "Active";
        _diagnostics.Record("connect_published");
    }

    private void FailConnectionDiagnostics(Exception ex)
    {
        _diagnostics.Increment(DiagnosticCounter.ConnectFailures);
        _diagnostics.LifecycleState = "Unknown";
        _diagnostics.Record("connect_failed", DiagnosticText.ExceptionSummary(ex));
    }

    /// <summary>共享 WebView2 环境：固定 UserDataFolder，避免默认目录被多实例/僵尸进程锁死导致 0x800705B4 超时。</summary>
    private static CoreWebView2Environment? _sharedEnv;
    private static readonly SemaphoreSlim EnvLock = new(1, 1);

    private static async Task<CoreWebView2Environment> GetSharedEnvironmentAsync()
    {
        if (_sharedEnv != null) return _sharedEnv;
        await EnvLock.WaitAsync().ConfigureAwait(true);
        try
        {
            if (_sharedEnv != null) return _sharedEnv;
            // Roaming\NexShell\webview2 —— 与 HostStore 同根，可写、可清、不抢 exe 旁默认缓存
            var dataDir = Path.Combine(HostStore.AppDir, "webview2");
            Directory.CreateDirectory(dataDir);
            // 多会话共用一个环境，UserDataFolder 唯一；每 tab 仍是独立 CoreWebView2Controller
            var opts = new CoreWebView2EnvironmentOptions
            {
                // 关后台节流，避免最小化/后台时初始化拖死
                AdditionalBrowserArguments = "--disable-features=CalculateNativeWinOcclusion,RendererCodeIntegrity",
            };
            _sharedEnv = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: dataDir,
                options: opts).ConfigureAwait(true);
            Log.Info($"WebView2 env ready: {dataDir}", "webview");
            return _sharedEnv;
        }
        finally { EnvLock.Release(); }
    }

    /// <summary>初始化 WebView2 并加载本地 xterm 页面（连接前调用一次）。
    /// 缺 terminal.html / Runtime 缺失 / 导航失败 / ready 超时都会抛异常，
    /// 由 MainWindow 回滚 tab 并展示明确失败，而不是成功动画+黑屏。</summary>
    public async Task InitAsync()
    {
        if (string.IsNullOrWhiteSpace(_htmlPath) || !File.Exists(_htmlPath))
        {
            _diagnostics.Increment(DiagnosticCounter.WebViewInitFailures);
            _diagnostics.Record("webview_init_failed", "reason=terminal_html_missing");
            throw new FileNotFoundException(
                "终端页面缺失，无法打开会话。请确认安装目录下存在 web/terminal.html。",
                _htmlPath);
        }

        _diagnostics.Increment(DiagnosticCounter.WebViewInitStarted);
        _diagnostics.Record("webview_init_start");
        _readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _jsReady = false;

        try
        {
            // 必须带 Environment：裸 EnsureCoreWebView2Async() 会抢 exe 旁默认 UserData，
            // 多 tab / 残留 msedgewebview2 / 并发初始化 → ERROR_TIMEOUT 0x800705B4。
            var env = await GetSharedEnvironmentAsync().ConfigureAwait(true);
            // 给一次重试：僵尸锁/首次建 profile 偶发超时，清 lock 文件再来
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var init = View.EnsureCoreWebView2Async(env);
                    var winner = await Task.WhenAny(init, Task.Delay(25_000)).ConfigureAwait(true);
                    if (winner != init)
                        throw new TimeoutException("EnsureCoreWebView2Async 超过 25s（0x800705B4 同类超时）");
                    await init.ConfigureAwait(true); // 传播真实异常
                    break;
                }
                catch (Exception ex) when (attempt < 2 && IsWebView2InitTimeout(ex))
                {
                    Log.Warn($"WebView2 初始化超时，清 profile 锁后重试: {ex.Message}", "webview");
                    TryClearWebView2Locks();
                    await Task.Delay(400).ConfigureAwait(true);
                }
            }
        }
        catch (Exception ex)
        {
            _diagnostics.Increment(DiagnosticCounter.WebViewInitFailures);
            _diagnostics.Record("webview_init_failed", DiagnosticText.ExceptionSummary(ex));
            throw new InvalidOperationException(
                "WebView2 初始化失败（请安装 Microsoft Edge WebView2 Runtime，或关掉残留的 msedgewebview2 后重试）：" + ex.Message, ex);
        }

        try
        {
            _diagnostics.BrowserVersion = View.CoreWebView2.Environment.BrowserVersionString;
        }
        catch { /* Runtime 版本读取失败只保留“未读取”，不影响初始化 */ }
        View.CoreWebView2.ProcessFailed -= OnWebView2ProcessFailed;
        View.CoreWebView2.ProcessFailed += OnWebView2ProcessFailed;
        _diagnostics.Record("webview_core_ready");

        View.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
        View.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
        // 关掉 WebView2 自带的浏览器右键菜单（刷新/查看源码等），改用下面的自绘终端右键菜单
        // （复制/粘贴/全选/清屏 + 设置背景，对齐 mac 版终端右键菜单）。
        // AreDefaultContextMenusEnabled=true 才能触发 ContextMenuRequested；
        // 处理器里只清默认项并塞自定义项，Handled 保持 false 让 WebView2 自己弹原生菜单。
        View.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
        View.CoreWebView2.Settings.IsStatusBarEnabled = false;
        View.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;
        // 右键菜单配色跟随 App 主题（WebView2 原生菜单走 PreferredColorScheme）
        try
        {
            View.CoreWebView2.Profile.PreferredColorScheme = ThemeManager.IsDark
                ? CoreWebView2PreferredColorScheme.Dark
                : CoreWebView2PreferredColorScheme.Light;
        }
        catch { /* 旧 runtime 无 Profile API 时忽略 */ }
        View.CoreWebView2.ContextMenuRequested -= OnContextMenuRequested;
        View.CoreWebView2.ContextMenuRequested += OnContextMenuRequested;

        var navFailed = (string?)null;
        void OnNav(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            View.CoreWebView2.NavigationCompleted -= OnNav;
            if (!e.IsSuccess)
            {
                navFailed = $"终端页面导航失败 (WebErrorStatus={e.WebErrorStatus})";
                _diagnostics.Increment(DiagnosticCounter.WebViewInitFailures);
                _diagnostics.Record("terminal_navigation_failed", "status=" + e.WebErrorStatus);
                _readyTcs?.TrySetResult(false);
            }
            else
            {
                _diagnostics.Record("terminal_navigation_completed");
            }
        }
        View.CoreWebView2.NavigationCompleted += OnNav;
        View.CoreWebView2.Navigate(new Uri(_htmlPath).AbsoluteUri);

        var completed = await Task.WhenAny(_readyTcs.Task, Task.Delay(ReadyTimeoutMs));
        if (completed != _readyTcs.Task)
        {
            _diagnostics.Increment(DiagnosticCounter.WebViewInitFailures);
            _diagnostics.Record("terminal_ready_timeout", "ms=" + ReadyTimeoutMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
            throw new TimeoutException("终端页面加载超时（xterm 未就绪）。请检查 web/terminal.html 与依赖资源。");
        }

        if (!await _readyTcs.Task)
        {
            _diagnostics.Increment(DiagnosticCounter.WebViewInitFailures);
            _diagnostics.Record("terminal_not_ready");
            throw new InvalidOperationException(navFailed ?? "终端页面未能就绪。");
        }
    }

    /// <summary>NRP-1：只观测 WebView2 进程故障，不做 Reload/重建，恢复动作留待后续阶段设计。</summary>
    private void OnWebView2ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        try
        {
            _diagnostics.Increment(DiagnosticCounter.WebView2ProcessFailedEvents);
            var kind = e.ProcessFailedKind.ToString();
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                _diagnostics.Increment(DiagnosticCounter.RendererUnresponsiveEvents);
            _diagnostics.Record("webview_process_failed",
                "kind=" + kind + ";reason=" + e.Reason);
        }
        catch { /* 诊断不得影响 WebView2 事件 */ }
    }

    private static bool IsWebView2InitTimeout(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException!)
        {
            var m = e.Message ?? "";
            if (m.Contains("0x800705B4", StringComparison.OrdinalIgnoreCase)) return true;
            if (m.Contains("超时", StringComparison.Ordinal)) return true;
            if (m.Contains("timed out", StringComparison.OrdinalIgnoreCase)) return true;
            if (m.Contains("timeout", StringComparison.OrdinalIgnoreCase)) return true;
            if (e is TimeoutException) return true;
            if (e is OperationCanceledException) return true;
        }
        return false;
    }

    /// <summary>清 WebView2 profile 里常见的 lock/单例文件（不删整个缓存，避免每次冷启动）。</summary>
    private static void TryClearWebView2Locks()
    {
        try
        {
            var dataDir = Path.Combine(HostStore.AppDir, "webview2");
            if (!Directory.Exists(dataDir)) return;
            foreach (var name in new[] { "lockfile", "SingletonLock", "SingletonCookie", "SingletonSocket" })
            {
                foreach (var f in Directory.EnumerateFiles(dataDir, name, SearchOption.AllDirectories))
                {
                    try { File.Delete(f); } catch { /* 占用中就跳过 */ }
                }
            }
        }
        catch { /* best-effort */ }
    }

    // ---------------------------------------------------------------------
    // 终端右键菜单：复制/粘贴/全选/清屏 + 设置背景(12 预设+恢复默认)
    // 对齐 mac App/AppDelegate+TermMenu.swift。
    //
    // **必须**走 WebView2 原生 ContextMenuItem：WPF ContextMenu 弹在 WebView2 HWND
    // 之上被 airspace 挡死，用户右键等于没反应（mac 截图那套菜单 Windows 上「不存在」的根因）。
    // ---------------------------------------------------------------------

    /// <summary>老仓库 TERM_BG_PRESETS（12 个预设，值 1:1 照搬 mac Self.termBgPresets）。</summary>
    public static readonly (string Id, string Name, string Color)[] TermBgPresets =
    {
        ("deep", "深灰", "#0f1419"), ("default", "默认", "#1e1f29"),
        ("night", "Night", "#1a1b26"), ("dracula", "Dracula", "#282a36"),
        ("solar", "Solarized", "#002b36"), ("cat", "Catppuccin", "#1e1e2e"),
        ("github", "GitHub", "#0d1117"), ("nord", "Nord", "#2e3440"),
        ("rose", "Rosé", "#191724"), ("tokyo", "Tokyo", "#16161e"),
        ("gray", "黑灰", "#1c1c1c"), ("black", "纯黑", "#000000"),
    };

    private void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        // Handled 必须保持 false：WebView2 才会用我们改过的 MenuItems 弹出原生菜单。
        // 设 true 等于自己负责画菜单——WPF Popup 又被 HWND airspace 挡死，右键等于没反应。
        var env = View.CoreWebView2?.Environment;
        if (env == null) return;

        var items = e.MenuItems;
        items.Clear();

        void AddCmd(string label, Action action)
        {
            var mi = env.CreateContextMenuItem(label, null, CoreWebView2ContextMenuItemKind.Command);
            mi.CustomItemSelected += (_, _) =>
            {
                // 回调在 WebView2 线程；切回 UI 线程再动剪贴板 / 终端
                try { View.Dispatcher.BeginInvoke(action); } catch { /* disposed */ }
            };
            items.Add(mi);
        }

        void AddSep()
        {
            items.Add(env.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator));
        }

        AddCmd("复制", () => _ = CopySelectionToClipboardAsync());
        AddCmd("粘贴", PasteFromClipboard);
        AddCmd("全选", () => { try { _ = View.CoreWebView2?.ExecuteScriptAsync("term.selectAll();"); } catch { } });
        AddSep();
        AddCmd("清屏", ClearScreen);
        AddSep();

        // 设置背景 ▸ 子菜单（原生 submenu，不靠 WPF Popup）
        var bgRoot = env.CreateContextMenuItem("设置背景", null, CoreWebView2ContextMenuItemKind.Submenu);
        var overrideHex = Terminal.TermBackgroundStore.Override;
        foreach (var p in TermBgPresets)
        {
            var isActive = string.Equals(p.Color, overrideHex, StringComparison.OrdinalIgnoreCase);
            var label = isActive ? p.Name + "  ✓" : p.Name;
            var mi = env.CreateContextMenuItem(label, null, CoreWebView2ContextMenuItemKind.Command);
            var color = p.Color;
            mi.CustomItemSelected += (_, _) =>
            {
                try
                {
                    View.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        Log.Info($"终端背景 → {color}", "ui");
                        Terminal.TermBackgroundStore.Set(color);
                    }));
                }
                catch { }
            };
            bgRoot.Children.Add(mi);
        }
        bgRoot.Children.Add(env.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator));
        var reset = env.CreateContextMenuItem("恢复配色默认", null, CoreWebView2ContextMenuItemKind.Command);
        reset.CustomItemSelected += (_, _) =>
        {
            try
            {
                View.Dispatcher.BeginInvoke(new Action(() =>
                {
                    Log.Info("终端背景 → 恢复配色默认", "ui");
                    Terminal.TermBackgroundStore.Reset();
                }));
            }
            catch { }
        };
        bgRoot.Children.Add(reset);
        items.Add(bgRoot);

        AddSep();
        AddCmd("放大字号", () => { _ = View.CoreWebView2?.ExecuteScriptAsync("window.pixSetFontSize && window.pixSetFontSize((window.termFontSize || 14) + 1);"); });
        AddCmd("缩小字号", () => { _ = View.CoreWebView2?.ExecuteScriptAsync("window.pixSetFontSize && window.pixSetFontSize(Math.max(8, (window.termFontSize || 14) - 1));"); });
    }

    private async Task CopySelectionToClipboardAsync()
    {
        var text = await GetSelectionAsync();
        if (!string.IsNullOrEmpty(text))
        {
            try { System.Windows.Clipboard.SetText(text); } catch { /* 剪贴板偶发占用，忽略 */ }
        }
    }

    private void PasteFromClipboard()
    {
        try
        {
            var text = System.Windows.Clipboard.GetText();
            if (!string.IsNullOrEmpty(text)) SendText(text);
        }
        catch { /* 剪贴板为空/占用，忽略 */ }
    }

    /// <summary>建立 SSH 交互式 shell。异常向上抛给 MainWindow 显示。
    /// <paramref name="keyPath"/> 非空时优先尝试私钥认证，失败/未配置则回退密码（对齐 mac NIOSSHSession）。
    /// <paramref name="proxy"/> 非空时经代理拨号（SOCKS5/SOCKS4/HTTP，SSH.NET 内置支持）。</summary>
    public async Task ConnectAsync(string host, int port, string user, string pass, string? keyPath = null, ProxyConfig? proxy = null)
    {
        if (_connected) Disconnect();
        var attempt = _lifecycle.Begin();   // 已关闭的会话不允许再发起连接
        BeginConnectionDiagnostics(attempt, DiagnosticBackend.SshNet);
        // 清掉首屏欢迎语 / 上一次会话残留，终端只留给远端真实输出
        ClearScreen();
        _isLocal = false;
        _host = host; _port = port; _user = user; _pass = pass; _keyPath = keyPath; _proxy = proxy;   // 存凭据给 SFTP 复用
        Log.Info($"SSH 连接中 {user}@{host}:{port}", "ssh");
        SetStatus($"连接 {user}@{host}:{port} …");
        try
        {
            await Task.Run(() => Connect(host, port, user, pass, keyPath, proxy, attempt));
            // await 期间可能已被 Dispose/Disconnect：旧建连结果必须作废，绝不复活已关闭的标签。
            _lifecycle.ThrowIfStale(attempt.Epoch);
        }
        catch (ConnectionSupersededException)
        {
            _diagnostics.Record("connect_superseded");
            throw;
        }
        catch (Exception ex) when (OpenSshFallbackPolicy.CanRetryWithOpenSsh(ex, keyPath, proxy != null)
                                   && LocateOpenSSH() != null)
        {
            // D-005：SSH.NET 与服务器算法不兼容时，改用系统 OpenSSH 走同一私钥重试。
            // 代理路径仍由 EnsureOpenSshSupported 严格拒绝，绝不静默直连。
            _diagnostics.SetBackend(DiagnosticBackend.OpenSsh);
            _diagnostics.Record("connect_backend_fallback", "backend=OpenSsh");
            Log.Warn($"SSH 算法协商失败，按 D-005 回退系统 OpenSSH: {ex.Message}", "ssh");
            ProxyConnectionPolicy.EnsureOpenSshSupported(proxy);
            await Task.Run(() => ConnectViaOpenSSH(host, port, user, ExpandKeyPath(keyPath!), attempt, "算法不兼容"));
            _lifecycle.ThrowIfStale(attempt.Epoch);
        }
        catch (Exception ex)
        {
            FailConnectionDiagnostics(ex);
            Log.Error($"SSH 认证/握手失败 {user}@{host}:{port}: {ex.Message}", "ssh");
            if (ex.Message.Contains("identification string", StringComparison.OrdinalIgnoreCase))
                Log.Warn($"SSH 在版本交换前被远端关闭 {user}@{host}:{port}（可能是服务端连接限制或旧连接尚未释放）", "ssh");
            throw;
        }
        _connected = true;
        FinishConnectionDiagnostics();
        Log.Info($"SSH 握手完成，已连接 {user}@{host}:{port}", "ssh");
        SetStatus($"已连接 {user}@{host}");
        // 不往终端写 [nexshell] connected —— 状态栏已有；终端只留远端 MOTD/提示符。
        try { ConnectedChanged?.Invoke(this, true); } catch { }
        FocusWhenReady();
    }

    /// <summary>
    /// 应用内本机终端：启动 cmd.exe / powershell 并把 stdout/stderr 接到 xterm，
    /// stdin 走标准输入。**禁止** Process.Start 弹外部 wt/cmd 窗口。
    /// 右键菜单走 InitAsync 已挂的 WebView2 ContextMenu（复制/粘贴/清屏/背景），与 SSH 会话相同。
    /// </summary>
    public async Task ConnectLocalAsync()
    {
        if (_connected) Disconnect();
        var attempt = _lifecycle.Begin();
        BeginConnectionDiagnostics(attempt, DiagnosticBackend.Local);
        ClearScreen();
        _isLocal = true;
        _host = "localhost";
        _port = 0;
        _user = Environment.UserName;
        _pass = "";
        _keyPath = null;
        _proxy = null;
        Log.Info("启动本机 shell …", "local");
        SetStatus("启动本机终端 …");
        try
        {
            await Task.Run(() => StartLocalShell(attempt));
            _lifecycle.ThrowIfStale(attempt.Epoch);
        }
        catch (ConnectionSupersededException)
        {
            _diagnostics.Record("connect_superseded");
            throw;
        }
        catch (Exception ex)
        {
            FailConnectionDiagnostics(ex);
            Log.Error($"本机 shell 启动失败: {ex.Message}", "local");
            throw;
        }
        _connected = true;
        FinishConnectionDiagnostics();
        Log.Info("本机 shell 已就绪", "local");
        SetStatus("本机终端");
        try { ConnectedChanged?.Invoke(this, true); } catch { }
        FocusWhenReady();
    }

    /// <summary>起本机 shell 子进程（重定向 stdio，CreateNoWindow）。优先 ComSpec/cmd，其次 powershell。</summary>
    private void StartLocalShell(ConnectionAttempt attempt)
    {
        _lifecycle.ThrowIfStale(attempt.Epoch);
        var shell = ResolveLocalShell(out var args);
        var psi = new ProcessStartInfo
        {
            FileName = shell,
            Arguments = args,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            // 输入也按 UTF-8，避免中文路径/命令乱码
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        // 给子进程一个可用的终端环境变量（即便没有真 ConPTY）
        psi.Environment["TERM"] = "xterm-256color";
        psi.Environment["COLORTERM"] = "truecolor";
        psi.Environment["NEXSHELL_LOCAL"] = "1";
        try { psi.Environment["COLUMNS"] = _cols.ToString(); } catch { }
        try { psi.Environment["LINES"] = _rows.ToString(); } catch { }

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (!proc.Start())
            throw new InvalidOperationException("无法启动本机 shell：" + shell);

        var published = false;
        try
        {
            // 与 Disconnect 的拆除互斥：会话若在启动与发布之间被关闭，就不发布任何资源。
            lock (_lifecycle.SyncRoot)
            {
                _lifecycle.ThrowIfStale(attempt.Epoch);
                _localProc = proc;
                _localStdin = proc.StandardInput.BaseStream;
                EnsureIoPipelines();
                // 退出时清连接态（对齐 SSH ReadPump finally）
                proc.Exited += (_, _) =>
                {
                    View.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_connected)
                        {
                            _connected = false;
                            Log.Info("本机 shell 已退出", "local");
                            SetStatus("本机终端已关闭");
                            try { ConnectedChanged?.Invoke(this, false); } catch { }
                        }
                    }));
                };

                _readThread = new Thread(() => LocalReadPump(proc))
                {
                    IsBackground = true,
                    Name = "local-shell-read"
                };
                _readThread.Start();
                published = true;
            }
        }
        finally
        {
            if (!published)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                try { proc.Dispose(); } catch { }
            }
        }
    }

    private static string ResolveLocalShell(out string args)
    {
        // cmd.exe：/K 保持交互；ComSpec 优先
        var comspec = Environment.GetEnvironmentVariable("ComSpec");
        if (!string.IsNullOrWhiteSpace(comspec) && File.Exists(comspec))
        {
            args = "/K chcp 65001>nul";
            return comspec;
        }
        var sysCmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        if (File.Exists(sysCmd))
        {
            args = "/K chcp 65001>nul";
            return sysCmd;
        }
        // 兜底 powershell
        args = "-NoLogo -NoExit";
        return "powershell.exe";
    }

    /// <summary>并行读 stdout + stderr，按 UTF-8 解码后 base64 推到 xterm（复用 SSH out 通路）。</summary>
    private void LocalReadPump(Process proc)
    {
        _diagnostics.Increment(DiagnosticCounter.ReadPumpStarted);
        _diagnostics.Record("read_pump_started", "backend=Local");
        var outs = new[] { proc.StandardOutput.BaseStream, proc.StandardError.BaseStream };
        var threads = new List<Thread>();
        foreach (var stream in outs)
        {
            var s = stream;
            var th = new Thread(() =>
            {
                var buf = new byte[4096];
                var decoder = Encoding.UTF8.GetDecoder();
                var chars = new char[Encoding.UTF8.GetMaxCharCount(buf.Length)];
                bool activeColor = false;
                string incompleteAnsi = "";
                try
                {
                    while (true)
                    {
                        int n;
                        try { n = s.Read(buf, 0, buf.Length); }
                        catch { break; }
                        if (n <= 0) break;
                        _diagnostics.Increment(DiagnosticCounter.OutputReads);
                        _diagnostics.Increment(DiagnosticCounter.OutputReadBytes, n);
                        _diagnostics.RecordDetailed("output_read", "bytes=" + n.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        int c = decoder.GetChars(buf, 0, n, chars, 0, flush: false);
                        var text = c > 0 ? new string(chars, 0, c) : "";

                        if (HighlightEnabled)
                        {
                            if (c == 0 && string.IsNullOrEmpty(incompleteAnsi)) continue;
                            var fullText = incompleteAnsi + text;
                            ExtractIncompleteANSI(fullText, out var complete, out incompleteAnsi);
                            if (complete.Length > 0) AppendOutputBuffer(complete);
                            if (complete.Length == 0) continue;

                            var decorated = Highlight.SemanticHighlight.Decorate(complete, ThemeManager.IsDark, ref activeColor);
                            EnqueueOutputBytes(Encoding.UTF8.GetBytes(decorated));
                        }
                        else
                        {
                            if (text.Length > 0)
                            {
                                AppendOutputBuffer(text);
                                EnqueueOutputBytes(Encoding.UTF8.GetBytes(text));
                            }
                        }
                    }
                }
                catch { /* 进程退出 */ }
            })
            { IsBackground = true, Name = "local-shell-stream" };
            th.Start();
            threads.Add(th);
        }
        foreach (var t in threads)
        {
            try { t.Join(); } catch { }
        }
        _diagnostics.Increment(DiagnosticCounter.ReadPumpExited);
        _diagnostics.Record("read_pump_exited", "backend=Local");
        // 双流出空：等进程退，Exited 事件会清 _connected
        try { proc.WaitForExit(500); } catch { }
    }

    // 后台线程：建立 SSH 会话 + 交互式 shell + 启动读线程。
    // try/finally：Connect/CreateShellStream 中途失败时释放 SshClient，避免句柄泄漏。
    private void Connect(string host, int port, string user, string pass, string? keyPath, ProxyConfig? proxy, ConnectionAttempt attempt)
    {
        _lifecycle.ThrowIfStale(attempt.Epoch);
        // 局域网 IP 直连时跳过 DNS/反向查找带来的数秒停顿：把主机名解析成 IP 再拨。
        // 解析失败则原样回退（主机名仍可连，只是可能慢）。
        var connectHost = ResolveFast(host);
        // FIDO2 硬件安全密钥（sk-*）：SSH.NET 无 sk 算法支持 → 整个会话走系统 OpenSSH 客户端。
        var expandedKey = keyPath != null ? ExpandKeyPath(keyPath) : null;
        if (expandedKey != null && IsFIDO2Key(expandedKey))
        {
            _diagnostics.SetBackend(DiagnosticBackend.OpenSsh);
            _diagnostics.Record("connect_backend_fallback", "backend=OpenSsh");
            ProxyConnectionPolicy.EnsureOpenSshSupported(proxy);
            ConnectViaOpenSSH(host, port, user, expandedKey, attempt, "FIDO2 硬件密钥需交互");
            return;
        }
        _lifecycle.ThrowIfStale(attempt.Epoch);
        var info = BuildConnectionInfo(connectHost, port, user, pass, keyPath, proxy, out var keyLoadError);
        if (expandedKey != null && OpenSshFallbackPolicy.IsPrivateKeyUnsupported(keyLoadError))
        {
            // D-005：私钥格式/加密方式不被 SSH.NET 支持，交系统 OpenSSH 处理（代理路径严格拒绝）。
            _diagnostics.SetBackend(DiagnosticBackend.OpenSsh);
            _diagnostics.Record("connect_backend_fallback", "backend=OpenSsh");
            ProxyConnectionPolicy.EnsureOpenSshSupported(proxy);
            Log.Warn($"私钥 {expandedKey} 不受 SSH.NET 支持，按 D-005 回退系统 OpenSSH", "ssh");
            ConnectViaOpenSSH(host, port, user, expandedKey, attempt, "私钥格式不受 SSH.NET 支持");
            return;
        }

        var ssh = new SshClient(info);
        ShellStream? shell = null;
        try
        {
            ssh.KeepAliveInterval = TimeSpan.FromSeconds(30);
            attempt.Token.ThrowIfCancellationRequested();
            new SshHostKeyGuard(host, port).Connect(ssh);
            _lifecycle.ThrowIfStale(attempt.Epoch);

            shell = ssh.CreateShellStream("xterm-256color", _cols, _rows, 0, 0, 4096);
            _lifecycle.ThrowIfStale(attempt.Epoch);

            // 与 Disconnect 的拆除互斥：发布字段与启动读泵只能在代次仍有效时发生。
            lock (_lifecycle.SyncRoot)
            {
                _lifecycle.ThrowIfStale(attempt.Epoch);
                _ssh = ssh;
                _shell = shell;
                ssh = null; // 所有权已转给字段，finally 不再 Dispose
                shell = null;

                EnsureIoPipelines();

                _readThread = new Thread(ReadPump) { IsBackground = true, Name = "ssh-read-pump" };
                _readThread.Start();
            }
        }
        finally
        {
            // 失效/失败路径：新建的客户端与 shell 一律就地释放，绝不回填到会话字段。
            if (ssh != null)
            {
                try { shell?.Dispose(); } catch { /* 失败路径清理 */ }
                try { ssh.Dispose(); } catch { /* 失败路径清理 */ }
            }
        }
    }

    // 后台读线程主体。ShellStream.Read 阻塞直到有数据；返回 0 表示通道关闭。
    private void ReadPump()
    {
        var shell = _shell;
        if (shell == null) return;
        _diagnostics.Increment(DiagnosticCounter.ReadPumpStarted);
        _diagnostics.Record("read_pump_started", "backend=SshNet");
        var buf = new byte[4096];
        // 跨 read 块保持多字节 UTF-8 状态，避免中文/emoji 被截断成 U+FFFD。
        var decoder = Encoding.UTF8.GetDecoder();
        var chars = new char[Encoding.UTF8.GetMaxCharCount(buf.Length)];
        bool activeColor = false;
        string incompleteAnsi = "";
        try
        {
            while (true)
            {
                int n = shell.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                _diagnostics.Increment(DiagnosticCounter.OutputReads);
                _diagnostics.Increment(DiagnosticCounter.OutputReadBytes, n);
                _diagnostics.RecordDetailed("output_read", "bytes=" + n.ToString(System.Globalization.CultureInfo.InvariantCulture));
                int c = decoder.GetChars(buf, 0, n, chars, 0, flush: false);
                var text = c > 0 ? new string(chars, 0, c) : "";

                if (HighlightEnabled)
                {
                    if (c == 0 && string.IsNullOrEmpty(incompleteAnsi)) continue;
                    var fullText = incompleteAnsi + text;
                    ExtractIncompleteANSI(fullText, out var complete, out incompleteAnsi);
                    if (complete.Length > 0) AppendOutputBuffer(complete);
                    if (complete.Length == 0) continue;

                    var decorated = Highlight.SemanticHighlight.Decorate(complete, ThemeManager.IsDark, ref activeColor);
                    EnqueueOutputBytes(Encoding.UTF8.GetBytes(decorated));
                }
                else
                {
                    if (text.Length > 0)
                    {
                        AppendOutputBuffer(text);
                        EnqueueOutputBytes(Encoding.UTF8.GetBytes(text));
                    }
                }
            }
        }
        catch
        {
            // 断开时 Read 会抛异常，属正常收尾。
        }
        finally
        {
            _diagnostics.Increment(DiagnosticCounter.ReadPumpExited);
            _diagnostics.Record("read_pump_exited", "backend=SshNet");
            View.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_connected)
                {
                    _connected = false;
                    _diagnostics.LifecycleState = "Quarantined";
                    Log.Info($"SSH 连接关闭 {_user}@{_host}:{_port}", "ssh");
                    SetStatus("连接已关闭");
                    // 不往终端写 [nexshell] session closed —— 状态栏已有。
                    ConnectedChanged?.Invoke(this, false);
                }
            }));
        }
    }

    // ---------------------------------------------------------------------
    // JS → C#
    // ---------------------------------------------------------------------
    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string json;
        try { json = e.TryGetWebMessageAsString(); }
        catch (Exception ex)
        {
            _diagnostics.Increment(DiagnosticCounter.BridgeExceptions);
            _diagnostics.Record("bridge_read_failed", DiagnosticText.ExceptionSummary(ex));
            return;
        }
        if (string.IsNullOrEmpty(json)) return;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var t = root.TryGetProperty("t", out var tv) ? tv.GetString() : null;
            switch (t)
            {
                case "in":
                    if (!IsActiveDiagnosticTarget()) ObserveInputTargetMismatch();
                    if (root.TryGetProperty("d", out var dv))
                    {
                        var data = dv.GetString();
                        if (!string.IsNullOrEmpty(data)) WriteInput(data, DiagnosticInputSource.Xterm);
                    }
                    break;

                case "resize":
                    var cols = root.TryGetProperty("cols", out var cv) ? cv.GetUInt32() : _cols;
                    var rows = root.TryGetProperty("rows", out var rv) ? rv.GetUInt32() : _rows;
                    ApplyResize(cols, rows);
                    break;

                case "title":
                    if (root.TryGetProperty("d", out var tt))
                    {
                        var title = tt.GetString();
                        if (!string.IsNullOrWhiteSpace(title))
                        {
                            Title = title!;
                            TitleChanged?.Invoke(this);
                        }
                    }
                    break;

                case "ready":
                    // 页面 listener 已挂上：冲刷 ready 前积压的 out/status，并兜底重发 theme。
                    _diagnostics.AdvancePageEpoch();
                    _diagnostics.Record("bridge_ready", "pending=" + _pendingMsgs.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    FlushPendingMessages();
                    if (_pendingSchemeJson != null) SendRawToTerm("{\"t\":\"theme\",\"theme\":" + _pendingSchemeJson + "}");
                    if (_pendingFocus) FocusWhenReady();
                    _readyTcs?.TrySetResult(true);
                    break;
            }
        }
        catch (Exception ex)
        {
            _diagnostics.Increment(DiagnosticCounter.BridgeExceptions);
            _diagnostics.Record("bridge_message_invalid", DiagnosticText.ExceptionSummary(ex));
            // 非法消息忽略。
        }
    }

    /// <summary>把输入写入当前 shell；返回 false 表示未真正入队/写入，调用方不得当作发送成功。</summary>
    private bool WriteInput(string data, DiagnosticInputSource source)
    {
        _diagnostics.Increment(DiagnosticCounter.InputEvents);
        if (!_connected || string.IsNullOrEmpty(data))
        {
            _diagnostics.Increment(DiagnosticCounter.InputRejected);
            return false;
        }
        var bytes = Encoding.UTF8.GetBytes(data);
        _diagnostics.RecordDetailed("input_received",
            "source=" + source + ";bytes=" + bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (_serialWriter != null)
        {
            var accepted = _serialWriter.EnqueueInput(bytes, out var status);
            if (accepted) return true; // 仅表示 Pending（已入队），不代表已写出/远端已执行
            _diagnostics.Increment(DiagnosticCounter.InputRejected);
            if (status == InputEnqueueStatus.RejectedClosed)
            {
                MarkSessionUnavailable("终端输入队列已关闭");
            }
            // RejectedFull：writer 已通过 onInputRejected 明确上报；不误判为连接断开（NRP-R001/R003）。
            return false;
        }
        WriteRawInputBytes(bytes);
        return _connected;
    }

    /// <summary>实际写入后端。countWrite=false 仅由串行写入 worker 使用，避免重复计数。</summary>
    private void WriteRawInputBytes(byte[] bytes, bool countWrite = true)
    {
        if (!_connected || bytes.Length == 0) return;
        if (countWrite) _diagnostics.Increment(DiagnosticCounter.WriteStarted);
        try
        {
            // 本机 shell：写 stdin
            if (_isLocal)
            {
                var stdin = _localStdin;
                if (stdin == null)
                {
                    if (countWrite) { _diagnostics.Increment(DiagnosticCounter.WriteUnknown); _diagnostics.Record("write_unknown", "backend=Local;reason=stream_missing"); }
                    MarkSessionUnavailable("本机 shell 输入流缺失");
                    return;
                }
                stdin.Write(bytes, 0, bytes.Length);
                stdin.Flush();
                if (countWrite) CompleteRawWrite(bytes.Length);
                return;
            }
            // FIDO2/OpenSSH 会话：写 ssh.exe stdin
            if (_isOpenSSH)
            {
                var stdin = _ossStdin;
                if (stdin == null)
                {
                    if (countWrite) { _diagnostics.Increment(DiagnosticCounter.WriteUnknown); _diagnostics.Record("write_unknown", "backend=OpenSsh;reason=stream_missing"); }
                    MarkSessionUnavailable("OpenSSH 输入流缺失");
                    return;
                }
                stdin.Write(bytes, 0, bytes.Length);
                stdin.Flush();
                if (countWrite) CompleteRawWrite(bytes.Length);
                return;
            }
            var shell = _shell;
            if (shell == null)
            {
                if (countWrite) { _diagnostics.Increment(DiagnosticCounter.WriteUnknown); _diagnostics.Record("write_unknown", "backend=SshNet;reason=channel_missing"); }
                MarkSessionUnavailable("SSH shell 通道缺失");
                return;
            }
            shell.Write(bytes, 0, bytes.Length);
            shell.Flush();
            if (countWrite) CompleteRawWrite(bytes.Length);
        }
        catch (Exception ex)
        {
            if (countWrite)
            {
                _diagnostics.Increment(DiagnosticCounter.WriteFailed);
                _diagnostics.Record("write_failed", DiagnosticText.ExceptionSummary(ex));
            }
            // 写入失败就是连接失活信号；不再静默吞掉，否则命令框会表现为无响应。
            MarkSessionUnavailable("终端写入失败: " + ex.Message);
        }
    }

    private void CompleteRawWrite(int byteCount)
    {
        _diagnostics.Increment(DiagnosticCounter.WriteCompleted);
        _diagnostics.ObserveNetworkActivity(); // NRP-R007：写成功代表网络活动，刷新半开判定的最近活动时间
        _diagnostics.RecordDetailed("write_completed",
            "bytes=" + byteCount.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>命令板用：把一段文本发送到当前 shell；返回是否真正入队/写入。</summary>
    public bool SendText(string data) => WriteInput(data, DiagnosticInputSource.CommandPanel);

    /// <summary>命令框/快捷键用：记录发送来源后走同一输入链路。</summary>
    internal bool SendCommandBoxText(string data) => WriteInput(data, DiagnosticInputSource.CommandBox);

    /// <summary>
    /// 一次性远端命令执行（独立通道，不干扰交互式 PTY shell）：工具面板/监控侧栏/系统信息用。
    /// 对齐 mac SSHSession.exec —— 新建一条 SshCommand 通道，跑完拿全部输出即关闭。
    /// </summary>
    public async Task<string> ExecAsync(string command, TimeSpan? timeout = null)
    {
        var effectiveTimeout = timeout is { TotalMilliseconds: > 0 } ? timeout.Value : TimeSpan.FromSeconds(20);

        // 静默空串是这次“命令无响应 + 系统信息采集失败”的根因之一：
        // 失败/空结果必须留下日志，调用方才能区分“远端真没输出”和“会话已经坏了”。
        string Finish(string? result)
        {
            var value = result ?? "";
            if (value.Length == 0
                || value.StartsWith("执行失败", StringComparison.Ordinal)
                || value.StartsWith("执行超时", StringComparison.Ordinal)
                || value.StartsWith("执行取消", StringComparison.Ordinal))
            {
                var snippet = command.Length > 80 ? command[..80] + "…" : command;
                var preview = value.Length > 500 ? value[..500] + "…" : value;
                Log.Warn($"Exec 异常结果 [{snippet}]: {preview}", "exec");
            }
            return value;
        }

        // 本机会话：另起一次性 cmd /c，不干扰交互 shell。
        if (_isLocal)
        {
            try
            {
                return await Task.Run(() =>
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                        Arguments = "/c " + command,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8,
                    };
                    using var p = Process.Start(psi);
                    if (p == null) return Finish("");
                    using var cts = new CancellationTokenSource(effectiveTimeout);
                    using var reg = cts.Token.Register(() => { try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { } });
                    var stdout = p.StandardOutput.ReadToEnd();
                    var stderr = p.StandardError.ReadToEnd();
                    p.WaitForExit((int)effectiveTimeout.TotalMilliseconds);
                    return Finish(string.IsNullOrEmpty(stdout) ? stderr : stdout);
                });
            }
            catch (Exception ex)
            {
                return Finish("执行失败: " + ex.Message);
            }
        }
        // FIDO2/OpenSSH 会话：另起一次性 ssh.exe 执行（-T 无 tty，跑完拿输出即退出），
        // 不干扰交互式 -tt 会话。host key 用 accept-new 与交互会话一致。
        if (_isOpenSSH)
        {
            var sshExe = LocateOpenSSH();
            if (sshExe == null) return Finish("执行失败: 未找到系统 OpenSSH 客户端");
            try
            {
                if (_ossProc is { HasExited: true })
                {
                    MarkSessionUnavailable("OpenSSH 进程已退出");
                    return Finish("执行失败: SSH 连接已断开");
                }
            }
            catch { /* HasExited 读取失败不阻断本次执行 */ }
            var sessionTokenOpenSsh = _sessionDisconnectCts?.Token ?? CancellationToken.None;
            using var callCtsOpenSsh = CancellationTokenSource.CreateLinkedTokenSource(sessionTokenOpenSsh);
            callCtsOpenSsh.CancelAfter(effectiveTimeout);
            var ctOpenSsh = callCtsOpenSsh.Token;
            return await Task.Run(() =>
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = sshExe,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        RedirectStandardInput = true,
                        CreateNoWindow = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8,
                    };
                    psi.ArgumentList.Add("-T");
                    psi.ArgumentList.Add("-p"); psi.ArgumentList.Add(_port.ToString());
                    psi.ArgumentList.Add("-i"); psi.ArgumentList.Add(ExpandKeyPath(_keyPath ?? ""));
                    psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("IdentitiesOnly=yes");
                    psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("StrictHostKeyChecking=accept-new");
                    psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("ServerAliveInterval=30");
                    // 只走密钥：禁止密码/交互提示（stdin 重定向下会卡死 ReadToEnd），
                    // FIDO2 的 Windows Hello PIN/触摸是 GUI 对话框，不受影响。
                    psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("PreferredAuthentications=publickey");
                    psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("NumberOfPasswordPrompts=0");
                    psi.ArgumentList.Add($"{_user}@{_host}");
                    psi.ArgumentList.Add(command);
                    using var p = Process.Start(psi);
                    if (p == null) return Finish("");
                    using var reg = ctOpenSsh.Register(() => { try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { } });
                    var stdout = p.StandardOutput.ReadToEnd();
                    var stderr = p.StandardError.ReadToEnd();
                    p.WaitForExit((int)effectiveTimeout.TotalMilliseconds);
                    if (ctOpenSsh.IsCancellationRequested)
                        return Finish(sessionTokenOpenSsh.IsCancellationRequested ? "执行取消: 会话已断开" : "执行超时");
                    return Finish(string.IsNullOrEmpty(stdout) ? stderr : stdout);
                }
                catch (Exception ex)
                {
                    return Finish("执行失败: " + ex.Message);
                }
            });
        }
        if (_ssh is not { IsConnected: true })
        {
            // 底层 SSH 客户端已失联但读泵可能还没收尾：同步 UI 状态，别再静默返回空串。
            MarkSessionUnavailable("SSH 客户端已断开");
            return Finish("执行失败: SSH 连接已断开");
        }
        var sessionToken = _sessionDisconnectCts?.Token ?? CancellationToken.None;
        using var callCts = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        callCts.CancelAfter(effectiveTimeout);
        var ct = callCts.Token;
        try
        {
            return await Task.Run(() =>
            {
                using var cmd = _ssh.CreateCommand(command);
                cmd.CommandTimeout = effectiveTimeout;
                ct.ThrowIfCancellationRequested();
                var result = cmd.Execute();
                return string.IsNullOrEmpty(result) ? (cmd.Error ?? "") : result;
            }, ct).WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return Finish(sessionToken.IsCancellationRequested ? "执行取消: 会话已断开" : "执行超时");
        }
        catch (Exception ex)
        {
            return Finish("执行失败: " + ex.Message);
        }
    }

    /// <summary>清屏（本地 xterm，不经过远端）：对齐 mac termClear 只清本地终端视图。</summary>
    public void ClearScreen()
    {
        try { _ = View.CoreWebView2?.ExecuteScriptAsync("term.clear();"); } catch { }
    }

    // ---------------------------------------------------------------------
    // 终端配色方案（Terminal/TermSchemes.cs）+ 背景覆盖色（Terminal/TermBackgroundStore.cs）
    // ---------------------------------------------------------------------
    private string? _pendingSchemeJson;
    private TermScheme? _lastScheme;

    /// <summary>把配色方案应用到本会话的 xterm.js（对齐 mac 版 TermScheme → NSColor 生效路径）。
    /// 页面可能尚未加载完成（EnsureCoreWebView2Async 之后 Navigate 是异步的），
    /// 这里立即尝试发送一次，同时把 JSON 存起来，等 JS 端 "ready" 消息到达后兜底重发一次，
    /// 保证无论时序如何最终都会生效。若已设置终端背景覆盖色，这里一并带上（只换背景，前景/ANSI 不变）。</summary>
    public void ApplyTermScheme(TermScheme scheme)
    {
        _lastScheme = scheme;
        SendThemeWithBackground(scheme, Terminal.TermBackgroundStore.Override);
    }

    /// <summary>只改背景色覆盖（对齐 mac applyTermBackground）：留前景/ANSI 不动，用最近一次的配色方案打底。
    /// <paramref name="hex"/> 为空字符串表示清除覆盖，恢复方案自带背景。</summary>
    public void ApplyBackgroundOverride(string hex)
    {
        var scheme = _lastScheme ?? Terminal.TermSchemeStore.Current;
        // 空 hex = 恢复默认：强制用 scheme 原背景，并再 fit 一次
        SendThemeWithBackground(scheme, string.IsNullOrEmpty(hex) ? null : hex);
        try
        {
            _ = View.CoreWebView2?.ExecuteScriptAsync(
                "try{if(window.term&&window.term.options){window.term.refresh(0,window.term.rows-1)}window.pixFit&&window.pixFit()}catch(e){}");
        }
        catch { /* ignore */ }
    }

    private void SendThemeWithBackground(TermScheme scheme, string? bgOverride)
    {
        var bg = string.IsNullOrEmpty(bgOverride) ? scheme.Background : bgOverride;
        var theme = new
        {
            background = bg,
            foreground = scheme.Foreground,
            cursor = scheme.Cursor,
            // xterm.js 的 theme 字段不接受 null（会在内部解析颜色时报错），没有选区色时退回前景色。
            selectionBackground = scheme.Selection ?? scheme.Foreground,
            black = scheme.Ansi[0], red = scheme.Ansi[1], green = scheme.Ansi[2], yellow = scheme.Ansi[3],
            blue = scheme.Ansi[4], magenta = scheme.Ansi[5], cyan = scheme.Ansi[6], white = scheme.Ansi[7],
            brightBlack = scheme.Ansi[8], brightRed = scheme.Ansi[9], brightGreen = scheme.Ansi[10], brightYellow = scheme.Ansi[11],
            brightBlue = scheme.Ansi[12], brightMagenta = scheme.Ansi[13], brightCyan = scheme.Ansi[14], brightWhite = scheme.Ansi[15],
        };
        var themeJson = JsonSerializer.Serialize(theme);
        _pendingSchemeJson = themeJson;
        // WebView2 控件底色与 scheme 同步，fit 未铺满时不再露系统黑。
        try
        {
            if (!string.IsNullOrEmpty(bg))
                View.DefaultBackgroundColor = HexToDrawingColor(bg);
        }
        catch { /* 非法 hex 忽略 */ }
        SendRawToTerm("{\"t\":\"theme\",\"theme\":" + themeJson + "}");
        // 强制再 fit 一次，消除半高/半截黑
        try { _ = View.CoreWebView2?.ExecuteScriptAsync("try{window.pixFit&&window.pixFit()}catch(e){}"); } catch { }
    }

    /// <summary>取 xterm 当前选区文本（用于「复制」菜单项写入系统剪贴板）。</summary>
    public async Task<string> GetSelectionAsync()
    {
        if (View.CoreWebView2 == null) return "";
        try
        {
            var raw = await View.CoreWebView2.ExecuteScriptAsync("term.getSelection()");
            return JsonSerializer.Deserialize<string>(raw) ?? "";
        }
        catch { return ""; }
    }

    /// <summary>
    /// SFTP 面板用：用与终端相同的主机+凭据新建并连接一个独立的 SftpClient。
    /// SftpClient 与 ShellStream 是两条独立连接，可并存。调用方负责 Dispose。
    /// </summary>
    public SftpClient CreateSftpClient()
    {
        if (!_connected) throw new InvalidOperationException("会话未连接");
        if (_isLocal) throw new InvalidOperationException("本机终端无远端 SFTP");
        if (_isOpenSSH)
            throw new InvalidOperationException(
                "系统 OpenSSH 回退会话暂不支持 SFTP 面板（该会话由 ssh.exe 持有，无法复用 SSH.NET 连接）。" +
                "文件传输请改用密码或普通密钥登录，或直接使用 scp/sftp 命令。");
        var info = BuildConnectionInfo(_host, _port, _user, _pass, _keyPath, _proxy);
        info.Timeout = TimeSpan.FromSeconds(30);
        var sftp = new SftpClient(info)
        {
            OperationTimeout = TimeSpan.FromSeconds(30)
        };
        try
        {
            new SshHostKeyGuard(_host, _port).Connect(sftp);
            return sftp;
        }
        catch
        {
            // RemoteFs 探测会将不支持 SFTP 的服务器回退到其他后端；失败客户端也必须
            // 立即释放，不能等 GC 回收 socket，Dropbear 对短时间残留连接尤其敏感。
            try { sftp.Dispose(); } catch { }
            throw;
        }
    }

    /// <summary>SCP 客户端（Dropbear 原生支持，无需 openssh-sftp-server）。</summary>
    public ScpClient CreateScpClient()
    {
        if (!_connected) throw new InvalidOperationException("会话未连接");
        if (_isLocal) throw new InvalidOperationException("本机终端无远端 SCP");
        if (_isOpenSSH)
            throw new InvalidOperationException(
                "系统 OpenSSH 回退会话暂不支持 SCP 面板（该会话由 ssh.exe 持有，无法复用 SSH.NET 连接）。" +
                "文件传输请改用密码或普通密钥登录，或直接使用 scp/sftp 命令。");
        var info = BuildConnectionInfo(_host, _port, _user, _pass, _keyPath, _proxy);
        info.Timeout = TimeSpan.FromSeconds(30);
        var scp = new ScpClient(info, RemotePathTransformation.ShellQuote);
        new SshHostKeyGuard(_host, _port).Attach(scp);
        return scp;
    }

    internal ScpClient CreateAndConnectScpClient()
    {
        if (!_connected) throw new InvalidOperationException("会话未连接");
        if (_isLocal) throw new InvalidOperationException("本机终端无远端 SCP");
        if (_isOpenSSH)
            throw new InvalidOperationException(
                "系统 OpenSSH 回退会话暂不支持 SCP 面板（该会话由 ssh.exe 持有，无法复用 SSH.NET 连接）。" +
                "文件传输请改用密码或普通密钥登录，或直接使用 scp/sftp 命令。");
        var info = BuildConnectionInfo(_host, _port, _user, _pass, _keyPath, _proxy);
        info.Timeout = TimeSpan.FromSeconds(30);
        var scp = new ScpClient(info, RemotePathTransformation.ShellQuote);
        try
        {
            new SshHostKeyGuard(_host, _port).Connect(scp);
            return scp;
        }
        catch
        {
            try { scp.Dispose(); } catch { }
            throw;
        }
    }

    /// <summary>展开 ~ 与环境变量，供私钥路径存在性检查与加载共用。</summary>
    internal static string ExpandKeyPath(string path)
    {
        path = path.Trim();
        if (path == "~")
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (path.StartsWith("~/") || path.StartsWith("~\\"))
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
        return Environment.ExpandEnvironmentVariables(path);
    }

    /// <summary>
    /// FIDO2 硬件安全密钥检测（sk-* 密钥，对齐 mac OpenSSHSession.isFIDO2Key）：
    /// 私钥 openssh-key-v1 的 public 段未加密，base64 解码后含
    /// `sk-ssh-ed25519@openssh.com` / `sk-ecdsa-sha2-nistp256@openssh.com` 类型字符串；
    /// 同名 .pub 是明文（第一段即类型），优先检查。
    /// </summary>
    internal static bool IsFIDO2Key(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var expanded = ExpandKeyPath(path);
        var skTypes = new[] { "sk-ssh-ed25519@openssh.com", "sk-ecdsa-sha2-nistp256@openssh.com" };
        try
        {
            var pub = File.ReadAllText(expanded + ".pub");
            foreach (var t in skTypes)
                if (pub.StartsWith(t, StringComparison.Ordinal)) return true;
        }
        catch { /* 无 .pub 或不可读，走私钥检测 */ }
        string text;
        try { text = File.ReadAllText(expanded); }
        catch { return false; }
        var b64 = string.Concat(text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l.StartsWith("-----", StringComparison.Ordinal)));
        byte[] decoded;
        try { decoded = Convert.FromBase64String(b64); }
        catch { return false; }
        var s = System.Text.Encoding.UTF8.GetString(decoded);
        return skTypes.Any(s.Contains);
    }

    /// <summary>定位系统 OpenSSH 客户端（Win10 22H2+/Win11 标准自带，且支持 FIDO2/Windows Hello）。</summary>
    internal static string? LocateOpenSSH()
    {
        try
        {
            var sys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "System32", "OpenSSH", "ssh.exe");
            if (File.Exists(sys)) return sys;
        }
        catch { }
        var path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(path))
        {
            foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var f = Path.Combine(dir.Trim(), "ssh.exe");
                    if (File.Exists(f)) return f;
                }
                catch { }
            }
        }
        return null;
    }

    /// <summary>
    /// D-005 回退会话（FIDO2 硬件密钥 / 私钥格式不受 SSH.NET 支持 / 算法不兼容）：
    /// 起系统 OpenSSH 子进程（-tt 伪终端），stdin/stdout 对接现有终端泵
    /// （对齐 StartLocalShell 的进程模式）。触摸/PIN/加密私钥口令等提示由系统 OpenSSH
    /// 原生处理，无需应用介入；known_hosts 仍沿用同一份标准文件做主机密钥校验。
    /// </summary>
    private void ConnectViaOpenSSH(string host, int port, string user, string keyPath, ConnectionAttempt attempt, string reason)
    {
        _lifecycle.ThrowIfStale(attempt.Epoch);
        var sshExe = LocateOpenSSH();
        if (sshExe == null)
        {
            throw new InvalidOperationException(
                $"本次连接需要系统 OpenSSH 回退（{reason}），当前系统未安装 ssh.exe。\n" +
                "可在「设置 → 系统 → 可选功能 → 添加功能 → OpenSSH 客户端」安装后重试。");
        }
        Log.Info($"按 D-005 回退系统 OpenSSH（{reason}）：{sshExe}", "ssh");
        var psi = new ProcessStartInfo
        {
            FileName = sshExe,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        psi.ArgumentList.Add("-tt");                                            // 强制伪终端
        psi.ArgumentList.Add("-p"); psi.ArgumentList.Add(port.ToString());
        psi.ArgumentList.Add("-i"); psi.ArgumentList.Add(keyPath);
        psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("IdentitiesOnly=yes"); // 只用自己的 key
        psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("StrictHostKeyChecking=accept-new"); // 首次自动记，之后校验
        psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("ServerAliveInterval=30");
        psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("PubkeyAuthentication=yes");
        psi.ArgumentList.Add($"{user}@{host}");
        // 不设 BatchMode：FIDO2/加密私钥/首次主机确认可能需要交互。
        // 不传算法白名单：由系统 OpenSSH 自行协商，避免覆盖其兼容算法集（旧版 8.x 亦无该选项）。
        psi.Environment["TERM"] = "xterm-256color";
        psi.Environment["COLORTERM"] = "truecolor";
        if (reason.Contains("FIDO2", StringComparison.Ordinal)) psi.Environment["NEXSHELL_FIDO2"] = "1";
        psi.Environment["NEXSHELL_OPENSSH_FALLBACK"] = reason;
        try { psi.Environment["COLUMNS"] = _cols.ToString(); } catch { }
        try { psi.Environment["LINES"] = _rows.ToString(); } catch { }

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (!proc.Start())
            throw new InvalidOperationException("无法启动 OpenSSH 客户端：" + sshExe);

        var published = false;
        try
        {
            lock (_lifecycle.SyncRoot)
            {
                _lifecycle.ThrowIfStale(attempt.Epoch);
                _ossProc = proc;
                _ossStdin = proc.StandardInput.BaseStream;
                _isOpenSSH = true;
                EnsureIoPipelines();
                proc.Exited += (_, _) =>
                {
                    View.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_connected)
                        {
                            _connected = false;
                            Log.Info($"OpenSSH 回退会话退出 {user}@{host}:{port}", "ssh");
                            SetStatus("连接已关闭");
                            try { ConnectedChanged?.Invoke(this, false); } catch { }
                        }
                    }));
                };
                _readThread = new Thread(() => OpenSSHReadPump(proc))
                {
                    IsBackground = true,
                    Name = "openssh-read-pump"
                };
                _readThread.Start();
                published = true;
            }
        }
        finally
        {
            if (!published)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                try { proc.Dispose(); } catch { }
            }
        }
    }

    /// <summary>
    /// OpenSSH 回退会话读泵：读 stdout（-tt 下远程全部输出在此），UTF-8 状态解码 + 语义高亮，
    /// base64 推 xterm（与 ReadPump 同通路）。stderr（ssh 自身连接消息）并行读出缓冲，
    /// 防管道写满阻塞；正常会话不往终端推（避免与远程输出混流），但连接失败
    /// （stdout 从未有数据且进程已退出）时把 stderr 原样推给终端 —— 用户必须看到
    /// "Bad owner or permissions" / "Host key verification failed" 这类真实失败原因。
    /// </summary>
    private void OpenSSHReadPump(Process proc)
    {
        _diagnostics.SetBackend(DiagnosticBackend.OpenSsh);
        _diagnostics.Increment(DiagnosticCounter.ReadPumpStarted);
        _diagnostics.Record("read_pump_started", "backend=OpenSsh");
        var stderrBuf = new byte[64 * 1024];
        var stderrLen = 0;
        var hadOutput = false;
        var outThread = new Thread(() =>
        {
            var buf = new byte[4096];
            var decoder = Encoding.UTF8.GetDecoder();
            var chars = new char[Encoding.UTF8.GetMaxCharCount(buf.Length)];
            bool activeColor = false;
            string incompleteAnsi = "";
            try
            {
                while (true)
                {
                    int n;
                    try { n = proc.StandardOutput.BaseStream.Read(buf, 0, buf.Length); }
                    catch { break; }
                    if (n <= 0) break;
                    hadOutput = true;
                    _diagnostics.Increment(DiagnosticCounter.OutputReads);
                    _diagnostics.Increment(DiagnosticCounter.OutputReadBytes, n);
                    _diagnostics.RecordDetailed("output_read", "bytes=" + n.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    int c = decoder.GetChars(buf, 0, n, chars, 0, flush: false);
                    var text = c > 0 ? new string(chars, 0, c) : "";

                    if (HighlightEnabled)
                    {
                        if (c == 0 && string.IsNullOrEmpty(incompleteAnsi)) continue;
                        var fullText = incompleteAnsi + text;
                        ExtractIncompleteANSI(fullText, out var complete, out incompleteAnsi);
                        if (complete.Length > 0) AppendOutputBuffer(complete);
                        if (complete.Length == 0) continue;

                        var decorated = Highlight.SemanticHighlight.Decorate(complete, ThemeManager.IsDark, ref activeColor);
                        EnqueueOutputBytes(Encoding.UTF8.GetBytes(decorated));
                    }
                    else
                    {
                        if (text.Length > 0)
                        {
                            AppendOutputBuffer(text);
                            EnqueueOutputBytes(Encoding.UTF8.GetBytes(text));
                        }
                    }
                }
            }
            catch { /* 进程退出 */ }
        })
        { IsBackground = true, Name = "openssh-out" };
        var errThread = new Thread(() =>
        {
            try
            {
                var sink = new byte[8192];
                while (true)
                {
                    int n;
                    try { n = proc.StandardError.BaseStream.Read(sink, 0, sink.Length); }
                    catch { break; }
                    if (n <= 0) break;
                    lock (stderrBuf)
                    {
                        var room = stderrBuf.Length - stderrLen;
                        if (room > 0) Array.Copy(sink, 0, stderrBuf, stderrLen, Math.Min(n, room));
                        stderrLen = Math.Min(stderrBuf.Length, stderrLen + n);
                    }
                }
            }
            catch { /* 进程退出 */ }
        })
        { IsBackground = true, Name = "openssh-err" };
        outThread.Start();
        errThread.Start();
        try { outThread.Join(); } catch { }
        try { errThread.Join(); } catch { }
        _diagnostics.Increment(DiagnosticCounter.ReadPumpExited);
        _diagnostics.Record("read_pump_exited", "backend=OpenSsh");
        try { proc.WaitForExit(500); } catch { }
        // 连接失败诊断：stdout 从未有数据（无 MOTD/提示符）且进程已退出 → 把 ssh 报错推给终端。
        if (!hadOutput)
        {
            string errText;
            lock (stderrBuf) { errText = Encoding.UTF8.GetString(stderrBuf, 0, stderrLen).Trim(); }
            if (errText.Length > 0)
            {
                // 用户反馈：Win11 目标机默认防火墙拦 22 → ssh 报 refused/timed out，
                // 附放行指引（与 MainWindow.IsFirewallLikely 同一诊断口径）。
                if (errText.Contains("refused", StringComparison.OrdinalIgnoreCase)
                    || errText.Contains("timed out", StringComparison.OrdinalIgnoreCase))
                {
                    errText += "\r\n—— 连接被拒绝/超时：若目标是 Windows 主机，可能是防火墙拦截了 SSH 22 端口。" +
                               "管理员 PowerShell 执行：New-NetFirewallRule -Name sshd -DisplayName 'OpenSSH Server' " +
                               "-Enabled True -Direction Inbound -Protocol TCP -Action Allow -LocalPort 22";
                }
                var lines = errText.Replace("\r\n", "\n").Split('\n');
                for (int i = 0; i < lines.Length; i++)
                    lines[i] = "\x1b[38;5;196m" + lines[i] + "\x1b[0m";   // 红色，对齐主题错误色
                errText = string.Join("\r\n", lines);
                View.Dispatcher.BeginInvoke(new Action(() => SendToTerm("out",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(errText)))));
                Log.Error($"FIDO2/OpenSSH 连接失败：{Encoding.UTF8.GetString(stderrBuf, 0, stderrLen).Trim().Replace("\n", " | ")}", "ssh");
            }
        }
    }

    /// <summary>
    /// 快路径解析：字面量 IP 直接返回；主机名用 DNS 解析，优先 IPv4，失败原样返回。
    /// 目的是避免 SSH.NET 内部对主机名做额外反向/多栈解析导致局域网 3–4s 停顿。
    /// </summary>
    private static string ResolveFast(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return host;
        if (System.Net.IPAddress.TryParse(host, out _)) return host;
        try
        {
            // 带超时的 DNS 解析，避免 LLMNR/NetBIOS 导致局域网卡顿 3-4 秒
            var task = System.Net.Dns.GetHostAddressesAsync(host);
            if (task.Wait(TimeSpan.FromMilliseconds(500)))
            {
                var addrs = task.Result;
                var v4 = addrs.FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
                if (v4 != null)
                {
                    Log.Info($"DNS 快解析 {host} → {v4}", "ssh");
                    return v4.ToString();
                }
                var any = addrs.FirstOrDefault();
                if (any != null)
                {
                    Log.Info($"DNS 快解析 {host} → {any}", "ssh");
                    return any.ToString();
                }
            }
            else
            {
                Log.Warn($"DNS 快解析超时 (500ms) {host}，降级原样直连", "ssh");
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"DNS 快解析失败 {host}: {ex.Message}，回退原主机名", "ssh");
        }
        return host;
    }

    /// <summary>
    /// 构造认证方式列表：私钥优先（配置了 keyPath 且能成功加载时），密码兜底——两种方式各只提交一次，
    /// 被拒即干净失败，不重试，避免反复尝试触发服务器端账号锁定（对齐 mac SSHUserAuthDelegate）。
    /// 私钥文件不存在/格式不受支持/已加密等任何加载失败：记日志并跳过，绝不抛异常、绝不阻塞密码路径。
    /// </summary>
    internal static ConnectionInfo BuildConnectionInfo(string host, int port, string user, string pass, string? keyPath, ProxyConfig? proxy) =>
        BuildConnectionInfo(host, port, user, pass, keyPath, proxy, out _);

    internal static ConnectionInfo BuildConnectionInfo(
        string host, int port, string user, string pass, string? keyPath, ProxyConfig? proxy, out Exception? keyLoadError)
    {
        keyLoadError = null;
        var methods = new List<Renci.SshNet.AuthenticationMethod>();
        if (!string.IsNullOrWhiteSpace(keyPath))
        {
            var expanded = ExpandKeyPath(keyPath);
            try
            {
                if (!File.Exists(expanded))
                {
                    Log.Warn($"私钥文件不存在或不可读: {expanded}", "ssh");
                }
                else
                {
                    var keyFile = new PrivateKeyFile(expanded);
                    methods.Add(new PrivateKeyAuthenticationMethod(user, keyFile));
                    Log.Info($"已加载私钥: {expanded}", "ssh");
                }
            }
            catch (Exception ex)
            {
                keyLoadError = ex;
                // D-005：主连接会据此改走系统 OpenSSH 的 -i；其它调用方（SFTP/SCP）仍只记日志。
                Log.Warn($"私钥加载失败(可能是不支持的格式/已加密)，跳过公钥认证 {expanded}: {ex.Message}", "ssh");
            }
        }
        if (!string.IsNullOrEmpty(pass)) methods.Add(new PasswordAuthenticationMethod(user, pass));

        // keyboard-interactive：相当多的服务器把 PasswordAuthentication 关了、只留 KbdInteractive
        // （以及各种 PAM/一次性口令场景）。不挂这条会直接"认证失败"，明明密码是对的。
        // 这里只自动回答"看起来是问密码"的 prompt（含 password/口令 字样且非回显），
        // 其余 prompt 一律留空——不去猜 2FA 验证码之类的东西。
        if (!string.IsNullOrEmpty(pass))
        {
            var kbd = new KeyboardInteractiveAuthenticationMethod(user);
            kbd.AuthenticationPrompt += (_, e) =>
            {
                foreach (var p in e.Prompts)
                {
                    var q = (p.Request ?? "").ToLowerInvariant();
                    if (!p.IsEchoed && (q.Contains("password") || q.Contains("口令") || q.Contains("密码")))
                        p.Response = pass;
                }
            };
            methods.Add(kbd);
        }

        if (methods.Count == 0) methods.Add(new PasswordAuthenticationMethod(user, pass ?? ""));

        // 代理策略校验（WIN-BUG-013A）：ssh-jump 或残缺配置严格报错，严禁静默降级为直连。
        ProxyConnectionPolicy.ValidateForSshConnection(proxy);

        ConnectionInfo info;
        if (proxy != null)
        {
            var proxyType = proxy.Type switch
            {
                ProxyType.Socks5 => Renci.SshNet.ProxyTypes.Socks5,
                ProxyType.Socks4 => Renci.SshNet.ProxyTypes.Socks4,
                ProxyType.Http => Renci.SshNet.ProxyTypes.Http,
                _ => throw new NotSupportedException($"不支持的代理类型: {proxy.Type}"),
            };
            Log.Info($"经代理 {proxy.Type} {proxy.Host}:{proxy.Port} 连接 {host}:{port}", "proxy");
            // 局域网直连：15s 太长，握手/TCP 超时压到 5s；失败更快露出错误而不是干等。
            info = new ConnectionInfo(host, port, user, proxyType, proxy.Host, proxy.Port,
                proxy.Username ?? "", proxy.Password ?? "", methods.ToArray())
            { Timeout = TimeSpan.FromSeconds(8) };
        }
        else
        {
            info = new ConnectionInfo(host, port, user, methods.ToArray()) { Timeout = TimeSpan.FromSeconds(5) };
        }

        // SSH.NET 2024.2 默认已启用全部自带算法；这里只重排提议顺序，现代优先、旧设备兜底。
        // 字典可改（Clear/Add），不能替换属性本身。
        PreferCompatibleAlgorithms(info);
        return info;
    }

    /// <summary>
    /// 保留 SSH.NET 全部已注册算法，仅按兼容优先序重排客户端提议列表。
    /// 库内已含：chacha/aes-ctr/aes-gcm/aes-cbc/3des、curve25519/ecdh/dh-group*、
    /// ed25519/ecdsa/rsa-sha2/ssh-rsa/ssh-dss、hmac-sha2/sha1(+etm)。
    /// 注意：blowfish-cbc / cast128-cbc 不在 SSH.NET 2024.2 实现内，无法凭空注册。
    /// </summary>
    internal static void PreferCompatibleAlgorithms(ConnectionInfo info)
    {
        PreferOrder(info.Encryptions, new[]
        {
            "chacha20-poly1305@openssh.com",
            "aes128-ctr", "aes192-ctr", "aes256-ctr",
            "aes128-gcm@openssh.com", "aes256-gcm@openssh.com",
            "3des-cbc",
            "aes128-cbc", "aes192-cbc", "aes256-cbc",
        });
        PreferOrder(info.KeyExchangeAlgorithms, new[]
        {
            "curve25519-sha256",
            "curve25519-sha256@libssh.org",
            "ecdh-sha2-nistp256",
            "ecdh-sha2-nistp384",
            "ecdh-sha2-nistp521",
            "diffie-hellman-group-exchange-sha256",
            "diffie-hellman-group14-sha256",
            "diffie-hellman-group16-sha512",
            "diffie-hellman-group14-sha1",
            "diffie-hellman-group-exchange-sha1",
            "diffie-hellman-group1-sha1",
        });
        PreferOrder(info.HostKeyAlgorithms, new[]
        {
            "ssh-ed25519",
            "ecdsa-sha2-nistp256",
            "ecdsa-sha2-nistp384",
            "ecdsa-sha2-nistp521",
            "rsa-sha2-512",
            "rsa-sha2-256",
            "ssh-rsa",
            "ssh-dss",
            "ssh-ed25519-cert-v01@openssh.com",
            "ecdsa-sha2-nistp256-cert-v01@openssh.com",
            "ecdsa-sha2-nistp384-cert-v01@openssh.com",
            "ecdsa-sha2-nistp521-cert-v01@openssh.com",
            "rsa-sha2-512-cert-v01@openssh.com",
            "rsa-sha2-256-cert-v01@openssh.com",
            "ssh-rsa-cert-v01@openssh.com",
            "ssh-dss-cert-v01@openssh.com",
        });
        PreferOrder(info.HmacAlgorithms, new[]
        {
            "hmac-sha2-256-etm@openssh.com",
            "hmac-sha2-512-etm@openssh.com",
            "hmac-sha2-256",
            "hmac-sha2-512",
            "hmac-sha1",
            "hmac-sha1-etm@openssh.com",
        });
    }

    /// <summary>按 preferred 顺序重建字典，未列出的算法追加在末尾（不丢库默认项）。</summary>
    private static void PreferOrder<T>(IDictionary<string, T> map, IReadOnlyList<string> preferred)
    {
        if (map == null || map.Count == 0) return;
        var remaining = new Dictionary<string, T>(map, StringComparer.Ordinal);
        map.Clear();
        foreach (var name in preferred)
        {
            if (remaining.TryGetValue(name, out var value))
            {
                map[name] = value;
                remaining.Remove(name);
            }
        }
        foreach (var kv in remaining)
            map[kv.Key] = kv.Value;
    }

    private void ApplyResize(uint cols, uint rows)
    {
        if (cols == 0 || rows == 0) return;
        _cols = cols;
        _rows = rows;
        if (!_connected) return;
        if (_serialWriter != null && _serialWriter.EnqueueResize(cols, rows)) return;
        SendPtyResizeSync(cols, rows);
    }

    /// <summary>
    /// PTY 尺寸同步（NRP-R006）：改用 SSH.NET 2026.0.1 公开 ShellStream.ChangeWindowSize，
    /// 彻底移除对私有字段 _channel 的反射依赖；失败记录诊断，不再静默吞掉。
    /// 注意：OpenSSH / 本机 shell 后端不经过本方法（其尺寸由进程环境/终端自身处理）。
    /// </summary>
    private void SendPtyResizeSync(uint cols, uint rows)
    {
        if (!_connected || cols == 0 || rows == 0) return;
        var shell = _shell;
        if (shell == null)
        {
            _diagnostics.Increment(DiagnosticCounter.ResizeFailed);
            _diagnostics.Record("resize_failed", "reason=shell_missing");
            return;
        }
        try
        {
            shell.ChangeWindowSize(cols, rows, 0, 0);
            _diagnostics.Increment(DiagnosticCounter.ResizeCompleted);
        }
        catch (Exception ex)
        {
            _diagnostics.Increment(DiagnosticCounter.ResizeFailed);
            _diagnostics.Record("resize_failed", DiagnosticText.ExceptionSummary(ex));
            // resize 失败不致命，但必须可观测（NRP-R006 验收：失败有诊断）。
        }
    }

    private void EnsureIoPipelines()
    {
        try { _sessionDisconnectCts?.Cancel(); } catch { }
        try { _sessionDisconnectCts?.Dispose(); } catch { }
        _sessionDisconnectCts = new CancellationTokenSource();

        try { _serialWriter?.Dispose(); } catch { }
        _serialWriter = new TerminalSerialWriter(bytes => WriteRawInputBytes(bytes, countWrite: false), SendPtyResizeSync,
            ex => MarkSessionUnavailable("终端串行写入失败: " + ex.Message), _diagnostics,
            reason => ReportInputRejected(reason));

        try { _outputBatcher?.Dispose(); } catch { }
        _outputBatcher = new TerminalOutputBatcher(ScheduleUiOutputDrain, diagnostics: _diagnostics,
            onDesync: dropped => ReportTerminalDesync(dropped));
    }

    private void EnqueueOutputBytes(byte[] utf8Bytes)
    {
        if (utf8Bytes.Length == 0) return;
        _diagnostics.ObserveNetworkActivity(); // NRP-R007：读泵收到远端数据，刷新半开判定的最近活动时间
        var batcher = _outputBatcher;
        if (batcher != null)
        {
            batcher.Enqueue(utf8Bytes);
            return;
        }
        var b64 = Convert.ToBase64String(utf8Bytes);
        View.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => SendToTerm("out", b64)));
    }

    private void ScheduleUiOutputDrain()
    {
        try
        {
            View.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(DrainOutputBatchOnUi));
        }
        catch { }
    }

    private void DrainOutputBatchOnUi()
    {
        var batcher = _outputBatcher;
        if (batcher == null) return;
        var batch = batcher.DrainBatch(out _);
        if (batch.Length == 0) return;
        SendToTerm("out", Convert.ToBase64String(batch));
    }

    // ---------------------------------------------------------------------
    // C# → JS
    // ---------------------------------------------------------------------
    private void SendToTerm(string type, string data)
    {
        var payload = "{\"t\":\"" + type + "\",\"d\":\"" + JsonEncode(data) + "\"}";
        EnqueueOrPost(payload);
    }

    /// <summary>JS ready 前入队，ready 后直接 Post；避免 MOTD/banner/status 在 listener 挂上前丢失。</summary>
    private void EnqueueOrPost(string payload)
    {
        lock (_pendingMsgLock)
        {
            if (!_jsReady)
            {
                if (_pendingMsgs.Count >= PendingMsgCap)
                {
                    _pendingMsgs.RemoveAt(0);
                    _diagnostics.Record("bridge_pending_overflow", "cap=" + PendingMsgCap.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                _pendingMsgs.Add(payload);
                _diagnostics.ObserveMax(DiagnosticCounter.OutputPendingMessages, _pendingMsgs.Count);
                return;
            }
        }
        PostWebMessage(payload);
    }

    private void FlushPendingMessages()
    {
        List<string> batch;
        lock (_pendingMsgLock)
        {
            _jsReady = true;
            batch = new List<string>(_pendingMsgs);
            _pendingMsgs.Clear();
        }
        foreach (var payload in batch)
            PostWebMessage(payload);
    }

    private void PostWebMessage(string payload)
    {
        var core = View.CoreWebView2;
        if (core == null) return;
        try
        {
            core.PostWebMessageAsString(payload);
            _diagnostics.Increment(DiagnosticCounter.OutputBridgePosts);
        }
        catch (Exception ex)
        {
            _diagnostics.Increment(DiagnosticCounter.OutputBridgeFailures);
            _diagnostics.Record("bridge_post_failed", DiagnosticText.ExceptionSummary(ex));
            /* 页面销毁/导航中忽略 */
        }
    }


    private void FocusWhenReady()
    {
        _diagnostics.Increment(DiagnosticCounter.FocusRestoreCalls);
        if (!_jsReady)
        {
            _pendingFocus = true;
            _diagnostics.Record("focus_restore", "deferred=true");
            return;
        }
        _pendingFocus = false;
        _diagnostics.RecordDetailed("focus_restore", "deferred=false");
        try { _ = View.CoreWebView2?.ExecuteScriptAsync("window.pixFocus && window.pixFocus();"); }
        catch { /* 页面销毁/导航中忽略 */ }
    }

    /// <summary>把键盘焦点交回终端（命令框 Esc / 发送后等场景，对齐 mac 回终端）。</summary>
    public void FocusTerminal()
    {
        try { View.Focus(); } catch { /* ignore */ }
        FocusWhenReady();
    }

    private static string JsonEncode(string s)
    {
        var sb = new StringBuilder(s.Length + 8);
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>直接发一段已构造好的 JSON 消息（用于 theme 这种"值本身是对象"的消息，
    /// 不能套用 SendToTerm 的字符串转义包装）。</summary>
    private void SendRawToTerm(string json)
    {
        // theme 等对象消息：ready 前也入队，避免与 out 一样在 listener 前丢失。
        EnqueueOrPost(json);
    }

    private void SetStatus(string s) => StatusChanged?.Invoke(this, s);

    // ---------------------------------------------------------------------
    // 生命周期收尾
    // ---------------------------------------------------------------------
    public void Disconnect()
    {
        bool was;
        _diagnostics.Increment(DiagnosticCounter.DisconnectCalls);
        _diagnostics.LifecycleState = "Closing";
        _diagnostics.Record("disconnect_begin");
        // 与后台建连的「发布资源」互斥：先使在途尝试失效，再拆除本会话的全部资源。
        lock (_lifecycle.SyncRoot)
        {
            _lifecycle.Invalidate();
            was = _connected;
            if (was)
            {
                if (_isLocal) Log.Info("主动关闭本机终端", "local");
                else Log.Info($"主动断开 {_user}@{_host}:{_port}", "ssh");
            }
            _connected = false;
            // 本机 shell
            try
            {
                if (_localProc is { HasExited: false })
                {
                    try { _localProc.Kill(entireProcessTree: true); } catch { try { _localProc.Kill(); } catch { } }
                }
            }
            catch { }
            try { _localStdin?.Dispose(); } catch { }
            try { _localProc?.Dispose(); } catch { }
            _localStdin = null;
            _localProc = null;
            // FIDO2/OpenSSH 子进程
            try
            {
                if (_ossProc is { HasExited: false })
                {
                    try { _ossProc.Kill(entireProcessTree: true); } catch { try { _ossProc.Kill(); } catch { } }
                }
            }
            catch { }
            try { _ossStdin?.Dispose(); } catch { }
            try { _ossProc?.Dispose(); } catch { }
            _ossStdin = null;
            _ossProc = null;
            _isOpenSSH = false;
            // 取消所有正在执行的 ExecAsync 调用与后台串行写/合批管线
            try { _sessionDisconnectCts?.Cancel(); } catch { }
            try { _sessionDisconnectCts?.Dispose(); } catch { }
            _sessionDisconnectCts = null;
            // NRP-R010/R011：Dispose 只发逻辑取消，不 Join。后台异步观测 worker 退出并记诊断，
            // 不虚报 Released——仅在确认 worker 退出后才记录实际释放；卡在不可取消底层写则保持 Quarantined。
            var writerToRelease = _serialWriter;
            try { writerToRelease?.Dispose(); } catch { }
            _serialWriter = null;
            if (writerToRelease != null)
                ObserveWriterRelease(writerToRelease);
            try { _outputBatcher?.Dispose(); } catch { }
            _outputBatcher = null;
            // SSH
            try { _shell?.Dispose(); } catch { }
            try { _ssh?.Disconnect(); } catch { }
            try { _ssh?.Dispose(); } catch { }
            _shell = null;
            _ssh = null;
            Interlocked.Exchange(ref _terminalDesynced, 0);
            _isLocal = false;
            // 禁止在 UI 线程同步 Join(2000) 造成关签冻结；流关闭后由后台读泵自行收尾。
            _readThread = null;
            _diagnostics.LifecycleState = "Quarantined";
            _diagnostics.Record("disconnect_quarantined", "state=Quarantined");
        }
        // 事件回调可能重入会话/UI，必须放在锁外。
        if (was)
        {
            try { ConnectedChanged?.Invoke(this, false); } catch { }
        }
        _fitTimer?.Stop();
    }


    /// <summary>关闭 tab 时调用：断开 SSH 并释放 WebView2。</summary>
    public void Dispose()
    {
        _diagnostics.Increment(DiagnosticCounter.DisposeCalls);
        _diagnostics.Record("dispose_begin");
        Disconnect();
        _lifecycle.Dispose();   // 此后 Begin() 拒绝任何新连接尝试
        _pass = "";
        _proxy = null;
        _keyPath = null;
        try
        {
            if (View.CoreWebView2 != null)
            {
                View.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
                View.CoreWebView2.ProcessFailed -= OnWebView2ProcessFailed;
                View.CoreWebView2.ContextMenuRequested -= OnContextMenuRequested;
            }
        }
        catch { }
        try { View.SizeChanged -= OnViewSizeChanged; } catch { }
        _fitTimer?.Stop();
        try { View.Dispose(); } catch { }
        _diagnostics.LifecycleState = "Quarantined";
        _diagnostics.Record("dispose_quarantined", "state=Quarantined");
    }
}
