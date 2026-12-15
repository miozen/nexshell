using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NexShell.Logging;
using NexShell.Sftp;
using NexShell.Sftp.RemoteFs;
using NexShell.Store;
using Renci.SshNet;
using Renci.SshNet.Sftp;

namespace NexShell;

/// <summary>
/// 远端文件浏览器：左侧远端目录树（懒加载）+ 右侧明细列表（文件名/大小/类型/修改时间）。
/// 工具按钮（返回上级/刷新/下载/上传/新建目录/删除/显示隐藏本地）由 MainWindow 的
/// bottom-dock 单行按钮驱动，调用本类的公开方法；本类本身不再画自己的工具条。
/// 远端连接复用「当前活动会话」的主机+凭据（<see cref="TerminalSession.CreateSftpClient"/>）。
/// </summary>
public partial class SftpPanel : UserControl
{
    // WPF {Binding Xxx} 只认属性，不认字段。
    private sealed class SftpNode
    {
        public string Path; public string Name; public bool Loaded;
        public SftpNode(string path, string name) { Path = path; Name = name; }
    }

    public event Action<string>? OnPathChange;
    /// <summary>双击远端文件（非目录）→ 安全读取并保留编码 → 绑定会话与后端上下文交给编辑器。</summary>
    public event Action<RemoteEditDocument>? OnOpenFile;
    /// <summary>右键「插入命令框」→ 把选中项路径交给命令框。</summary>
    public event Action<string>? OnInsertToCommand;

    /// <summary>远端执行命令（智能打包传输需要）：宿主注入当前活动会话的 <see cref="TerminalSession.ExecAsync"/>。
    /// 对齐 mac SFTPPanel.execRunner。</summary>
    public Func<string, Task<string>>? ExecRunner { get; set; }
    /// <summary>用户在 SFTP 里主动进目录（双击/树点击/上级）→ 命令框据此反向 cd 终端。
    /// 注意：命令框驱动的 <see cref="Navigate"/> 不会触发这个事件，否则会来回死循环。</summary>
    public event Action<string>? OnUserNavigate;

    /// <summary>打包传输开关（默认开，%APPDATA%\NexShell\sftp_pack_transfer.json，对齐 mac UserDefaults nexshell.sftp.packTransfer）。</summary>
    private static readonly string PackTransferPath = Path.Combine(HostStore.AppDir, "sftp_pack_transfer.json");
    private bool _packTransferEnabled = LoadPackTransferPref();
    public bool PackTransferEnabled
    {
        get => _packTransferEnabled;
        set
        {
            _packTransferEnabled = value;
            try { File.WriteAllText(PackTransferPath, value ? "true" : "false"); } catch { /* 静默 */ }
        }
    }
    private static bool LoadPackTransferPref()
    {
        try
        {
            if (!File.Exists(PackTransferPath)) return true; // 默认开
            var t = File.ReadAllText(PackTransferPath).Trim().ToLowerInvariant();
            if (t is "false" or "0" or "off") return false;
            return true;
        }
        catch { return true; }
    }

    /// <summary>当前远端目录（命令框 cd 同步用，对齐 mac currentRemotePath）。</summary>
    public string CurrentRemotePath => _remoteDir;

    /// <summary>外部（命令框 cd）驱动切目录：不触发 OnUserNavigate。</summary>
    public void Navigate(string path)
    {
        RefreshRemoteDetail(string.IsNullOrEmpty(path) ? "/" : path);
    }

    /// <summary>用户在面板里主动进入某目录：刷新 + 反向通知命令框同步 cd。</summary>
    private void EnterDirectory(string path)
    {
        RefreshRemoteDetail(path);
        OnUserNavigate?.Invoke(_remoteDir);
    }

    private TerminalSession? _session;
    private IRemoteFs? _remoteFs;
    private string _remoteDir = "/";
    private List<FsRow> _remoteEntries = new();
    private readonly RemoteDirectoryRefreshCoordinator _refreshCoordinator = new();

    // 打开编辑器前的下载与 SSH/SFTP 生命周期必须串起来。否则用户双击文件后立即
    // 断开，旧下载仍会占着独立 SFTP 连接，与下一次 SSH 握手并发（Dropbear 尤其敏感）。
    private readonly object _editorOpenLock = new();
    private readonly SemaphoreSlim _cleanupGate = new(1, 1);
    private CancellationTokenSource _editorOpenCts = new();
    private Task? _editorOpenTask;

    // SFTP 后端探测本身也会建立独立 SSH 连接。断开时必须等它结束，不能只让 epoch
    // 在完成后丢弃结果，否则 Dropbear 仍可能在新终端握手时看到旧探测连接。
    private readonly object _sftpConnectLock = new();
    private CancellationTokenSource? _sftpConnectCts;
    private Task? _sftpConnectTask;

    private string _localDir;
    private List<FsRow> _localEntries = new();
    private bool _localHidden = true;
    private UI.ChmodWindow? _chmodWindow;


    public SftpPanel()
    {
        InitializeComponent();
        _localDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        RunSftpUiTask(LoadLocal(_localDir), "加载本地目录");
    }

    private void RunSftpUiTask(Task task, string operationName)
    {
        AsyncTaskObserver.Observe(task, "sftp", operationName, err =>
        {
            Dispatcher.BeginInvoke(() => StatusLabel.Text = $"{operationName}失败: {err}");
        });
    }

    /// <summary>S1/R4：所有远端目录刷新入口统一观测，避免 fire-and-forget 静默丢异常。</summary>
    private void RefreshRemoteDetail(string path) =>
        RunSftpUiTask(LoadRemoteDetail(path), "刷新远端目录");

    /// <summary>S1/R4：远端临时资源清理命令统一观测（失败会记日志，不会变成未观测异常）。</summary>
    private void ObserveRemoteCleanup(string command)
    {
        var runner = ExecRunner;
        if (runner == null) return;
        AsyncTaskObserver.Observe(runner(command), "sftp", "清理远端临时文件");
    }

    /// <summary>尽力删除失败/取消后遗留的远端临时文件（S1：上传失败不得留 *.nexshell.part.*）。</summary>
    private void BestEffortDeleteRemote(IRemoteFs fs, string path)
    {
        AsyncTaskObserver.Observe(Task.Run(() =>
        {
            try
            {
                if (!fs.Connected) return;
                if (fs.Exists(path)) fs.Delete(path, isDir: false);
            }
            catch (Exception ex) { Log.Warn($"清理远端临时文件失败 {path}: {ex.Message}", "sftp"); }
        }), "sftp", "清理远端临时文件");
    }

    /// <summary>远端 exec 不支持中断底层调用，但 UI 侧必须能响应取消并观测仍在途的命令。</summary>
    private static async Task<string> ExecWithCancellation(
        Func<string, Task<string>> runner, string command, System.Threading.CancellationToken token)
    {
        var task = runner(command);
        try { return await task.WaitAsync(token); }
        catch (OperationCanceledException)
        {
            AsyncTaskObserver.Observe(task, "sftp", "取消后在途的远端命令");
            throw;
        }
    }

    // =====================================================================
    // 会话 / 连接 — 统一后端 RemoteFs
    // =====================================================================
    public void SetSession(TerminalSession? session)
    {
        if (ReferenceEquals(_session, session)) return;
        _refreshCoordinator.Invalidate();
        RunSftpUiTask(CleanupAsync(), "清理 SFTP 连接");
        _session = session;
        _remoteDir = "/";
        _remoteEntries.Clear(); RemoteList.ItemsSource = null;
        RemoteTree.Items.Clear();
        OnPathChange?.Invoke("远端未连接");
    }

    private readonly SftpConnectionEpoch _connectEpoch = new();
    public void ConnectIfNeeded()
    {
        if (_remoteFs is { Connected: true }) return;
        if (_session is not { Connected: true }) { OnPathChange?.Invoke("远端未连接"); return; }
        if (_session.SourceHost?.IsLocal == true) { OnPathChange?.Invoke("本机终端（无远端）"); StatusLabel.Text = "本机终端无 SFTP"; return; }
        var session = _session;
        var gen = _connectEpoch.Advance();
        var cts = new CancellationTokenSource();
        lock (_sftpConnectLock)
        {
            if (_sftpConnectTask is { IsCompleted: false })
            {
                cts.Dispose();
                return;
            }
            _sftpConnectCts = cts;
            _sftpConnectTask = ConnectRemoteFsAsync(session, gen, cts);
        }
        OnPathChange?.Invoke("连接中…");
        StatusLabel.Text = "连接中…";
    }

    private async Task ConnectRemoteFsAsync(TerminalSession session, int gen, CancellationTokenSource cts)
    {
        IRemoteFs? fs = null;
        try
        {
            fs = await RemoteFsFactory.Connect(session, cts.Token).ConfigureAwait(false);
            var label = fs is ScpAdapter ? "SCP" : (fs is ProcAdapter ? "SFTP(exec)" : "SFTP");
            await Dispatcher.InvokeAsync(() =>
            {
                if (!_connectEpoch.IsCurrent(gen) || cts.IsCancellationRequested) { Log.Info($"丢弃过期 SFTP 连接 gen={gen}", "sftp"); fs?.Dispose(); fs = null; return; }
                if (!ReferenceEquals(_session, session)) { fs?.Dispose(); return; }
                if (session is not { Connected: true }) { fs?.Dispose(); return; }
                if (_remoteFs is { Connected: true }) { fs?.Dispose(); return; }
                _remoteFs = fs;
                _remoteDir = fs.WorkingDirectory;
                BuildTreeRoot();
                RefreshRemoteDetail(_remoteDir);
                StatusLabel.Text = $"{label} 已连接";
            });
        }
        catch (OperationCanceledException)
        {
            Log.Info($"SFTP 探测已取消 gen={gen}", "sftp");
            try { fs?.Dispose(); } catch { }
        }
        catch (Exception ex)
        {
            await Dispatcher.InvokeAsync(() => { if (_connectEpoch.IsCurrent(gen) && !cts.IsCancellationRequested) { StatusLabel.Text = "连接失败: " + ex.Message; OnPathChange?.Invoke("远端未连接"); } });
        }
        finally
        {
            lock (_sftpConnectLock)
            {
                if (ReferenceEquals(_sftpConnectCts, cts))
                {
                    _sftpConnectCts = null;
                    _sftpConnectTask = null;
                }
            }
            cts.Dispose();
        }
    }

    private void DisconnectSftp()
    {
        var gen = _connectEpoch.Advance();
        _refreshCoordinator.Invalidate();
        var fs = _remoteFs;
        _remoteFs = null;
        _remoteDir = "/";
        try { fs?.Dispose(); } catch { }
        if (fs != null) Log.Info($"SFTP 已释放 gen={gen}", "sftp");
        Dispatcher.InvokeAsync(() =>
        {
            if (_connectEpoch.IsCurrent(gen))
            {
                _remoteEntries.Clear();
                RemoteList.ItemsSource = null;
                RemoteTree.Items.Clear();
            }
        });
    }

    /// <summary>
    /// 取消正在为编辑器读取的远端文件，并在释放 SFTP 后等待读取任务退出。
    /// 重连路径必须 await 本方法，避免 Dropbear 在旧文件通道尚未收尾时拒绝新 SSH 握手。
    /// </summary>
    public async Task CleanupAsync()
    {
        await _cleanupGate.WaitAsync().ConfigureAwait(true);
        try { await CleanupCoreAsync().ConfigureAwait(true); }
        finally { _cleanupGate.Release(); }
    }

    private async Task CleanupCoreAsync()
    {
        CancellationTokenSource cts;
        Task? editorOpen;
        CancellationTokenSource? connectCts;
        Task? sftpConnect;
        lock (_editorOpenLock)
        {
            cts = _editorOpenCts;
            _editorOpenCts = new CancellationTokenSource();
            editorOpen = _editorOpenTask;
        }
        lock (_sftpConnectLock)
        {
            connectCts = _sftpConnectCts;
            sftpConnect = _sftpConnectTask;
        }

        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        try { connectCts?.Cancel(); } catch (ObjectDisposedException) { }
        DisconnectSftp();

        if (sftpConnect != null)
        {
            try { await sftpConnect.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(true); }
            catch (TimeoutException)
            {
                // 探测底层无法中断时不能让清理/重连无限阻塞；在途任务继续被观测以免异常丢失。
                AsyncTaskObserver.Observe(sftpConnect, "sftp", "超时后的 SFTP 探测");
                Log.Warn("等待 SFTP 探测收尾超时，已继续清理并重连", "sftp");
            }
            catch (Exception ex) { Log.Warn($"等待 SFTP 探测收尾失败: {ex.Message}", "sftp"); }
        }

        if (editorOpen != null)
        {
            try { await editorOpen.ConfigureAwait(true); }
            catch (Exception ex) { Log.Warn($"等待远端编辑读取收尾失败: {ex.Message}", "sftp"); }
        }
        cts.Dispose();
    }

    // =====================================================================
    // 远端目录树（懒加载）
    // =====================================================================
    private void BuildTreeRoot()
    {
        RemoteTree.Items.Clear();
        var root = MakeTreeItem(new SftpNode("/", "/"));
        RemoteTree.Items.Add(root);
        root.IsExpanded = true;
    }

    private TreeViewItem MakeTreeItem(SftpNode node)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(new TextBlock
        {
            Text = "📁",
            Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0xBD, 0x4A)),
            Margin = new Thickness(0, 0, 5, 0),
        });
        // 必须 DynamicResource：静态 Resources[] 取到的是创建瞬间的 brush 引用，
        // 主题切换后不跟色；暗色下若残留浅色主题 brush 会变成黑字压黑底。
        var nameTb = new TextBlock { Text = node.Name };
        nameTb.SetResourceReference(TextBlock.ForegroundProperty, "BrushText");
        header.Children.Add(nameTb);
        var item = new TreeViewItem { Header = header, Tag = node };
        // 强制整项前景也绑主题，防 TreeViewItem 模板/系统默认吃掉
        item.SetResourceReference(Control.ForegroundProperty, "BrushText");
        item.Items.Add(new TextBlock { Text = "加载中…" }); // 占位子项，使展开箭头出现
        item.Expanded += TreeItem_Expanded;
        return item;
    }

    private void TreeItem_Expanded(object sender, RoutedEventArgs e)
    {
        if (sender is not TreeViewItem item || item.Tag is not SftpNode node) return;
        if (node.Loaded) return;
        node.Loaded = true;
        var fs = _remoteFs;
        if (fs is not { Connected: true } || !fs.SupportsTree) { item.Items.Clear(); return; }
        var path = node.Path;
        var connectGen = _connectEpoch.Current;
        System.Threading.Tasks.Task.Run(() =>
        {
            List<FsRow>? dirs = null;
            try { dirs = fs.ListTreeChildren(path); }
            catch { }
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_connectEpoch.IsCurrent(connectGen) || !ReferenceEquals(_remoteFs, fs)) return;
                item.Items.Clear();
                foreach (var d in dirs ?? new())
                    item.Items.Add(MakeTreeItem(new SftpNode(JoinRemote(path, d.Name), d.Name)));
            }));
        });
    }

    private void RemoteTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (RemoteTree.SelectedItem is TreeViewItem { Tag: SftpNode node })
            EnterDirectory(node.Path);
    }

    // =====================================================================
    // 远端明细列表 — 统一用 IRemoteFs
    // =====================================================================
    private async Task LoadRemoteDetail(string dir)
    {
        var fs = _remoteFs;
        var session = _session;
        if (fs is not { Connected: true } || session == null) return;

        var targetDir = string.IsNullOrEmpty(dir) ? "/" : dir;
        var previousDir = _remoteDir;
        var connectGen = _connectEpoch.Current;
        var ticket = _refreshCoordinator.Begin(targetDir, connectGen, out var ct);

        _remoteDir = targetDir;
        OnPathChange?.Invoke(targetDir);
        if (!string.Equals(previousDir, targetDir, StringComparison.Ordinal))
        {
            RemoteList.ItemsSource = null;
            _remoteEntries = new List<FsRow>();
        }

        List<FsRow>? entries = null;
        Exception? failure = null;
        try
        {
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    entries = fs.ListDirectory(targetDir);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            }, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (ct.IsCancellationRequested) return;
        if (failure != null)
        {
            if (_refreshCoordinator.CanShowFailure(ticket, _connectEpoch.Current)
                && ReferenceEquals(_remoteFs, fs)
                && ReferenceEquals(_session, session))
            {
                StatusLabel.Text = "列目录失败: " + failure.Message;
                RemoteList.ItemsSource = null;
                _remoteEntries = new List<FsRow>();
            }
            return;
        }

        if (!_refreshCoordinator.CanApply(
                ticket,
                _connectEpoch.Current,
                ReferenceEquals(_remoteFs, fs) && ReferenceEquals(_session, session) && fs.Connected))
        {
            return;
        }

        var finalEntries = entries ?? new List<FsRow>();
        RemoteList.ItemsSource = null;
        RemoteList.ItemsSource = finalEntries;
        _remoteEntries = finalEntries;
    }

    private void RemoteList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RemoteList.SelectedItem is not FsRow r) return;
        if (r.IsDir) EnterDirectory(JoinRemote(_remoteDir, r.Name));
        else BeginOpenRemoteFileForEdit(r);
    }

    // =====================================================================
    // 内置编辑器：双击文件 / 右键"打开" → 安全读取并绑定上下文 → 交给 EditorWindow
    // =====================================================================
    private const int MaxEditorFileBytes = 4 * 1024 * 1024;

    private sealed class BoundedMemoryStream : MemoryStream
    {
        private readonly int _maxBytes;
        public BoundedMemoryStream(int maxBytes) => _maxBytes = maxBytes;

        public override void Write(byte[] buffer, int offset, int count)
        {
            EnsureCapacityWithinLimit(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            EnsureCapacityWithinLimit(buffer.Length);
            base.Write(buffer);
        }

        public override void WriteByte(byte value)
        {
            EnsureCapacityWithinLimit(1);
            base.WriteByte(value);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            EnsureCapacityWithinLimit(count);
            return base.WriteAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            EnsureCapacityWithinLimit(buffer.Length);
            return base.WriteAsync(buffer, cancellationToken);
        }

        private void EnsureCapacityWithinLimit(int extra)
        {
            if (Length + extra > _maxBytes)
                throw new InvalidDataException($"文件过大（>{_maxBytes / (1024 * 1024)}MB），请先下载");
        }
    }

    private void BeginOpenRemoteFileForEdit(FsRow r)
    {
        Task task;
        lock (_editorOpenLock)
        {
            task = OpenRemoteFileForEditAsync(r, _editorOpenCts.Token);
            _editorOpenTask = task;
        }
    }

    private async Task OpenRemoteFileForEditAsync(FsRow r, CancellationToken cancellationToken)
    {
        var fs = _remoteFs;
        var session = _session;
        var targetDir = _remoteDir;
        var connectGen = _connectEpoch.Current;
        if (fs is not { Connected: true } || session == null) return;
        if (r.Size > MaxEditorFileBytes) { StatusLabel.Text = "文件过大（>4MB），请先下载"; return; }
        var remote = JoinRemote(targetDir, r.Name);
        StatusLabel.Text = $"打开 {r.Name} …";
        try
        {
            Log.Info($"读取远端文件开始 {remote}", "editor");
            byte[] rawBytes;
            using (var ms = new BoundedMemoryStream(MaxEditorFileBytes))
            {
                if (fs is SftpAdapter sftp)
                    await sftp.DownloadFileAsync(remote, ms, cancellationToken);
                else
                    await Task.Run(() => fs.DownloadFile(remote, ms, cancellationToken: cancellationToken), cancellationToken);
                rawBytes = ms.ToArray();
            }
            cancellationToken.ThrowIfCancellationRequested();
            Log.Info($"读取远端文件完成 {remote}（{rawBytes.Length} 字节）", "editor");
            if (cancellationToken.IsCancellationRequested
                || !ReferenceEquals(_remoteFs, fs)
                || !ReferenceEquals(_session, session)
                || !_connectEpoch.IsCurrent(connectGen)
                || !fs.Connected)
            {
                return;
            }

            var decoded = RemoteTextEncoding.Decode(rawBytes, MaxEditorFileBytes);
            cancellationToken.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_remoteFs, fs)
                || !ReferenceEquals(_session, session)
                || !_connectEpoch.IsCurrent(connectGen)
                || !fs.Connected)
            {
                return;
            }

            StatusLabel.Text = "";
            Log.Info($"打开远端文件 {remote}（{decoded.Text.Length} 字符，{decoded.Metadata.Name}）", "editor");
            OnOpenFile?.Invoke(new RemoteEditDocument(
                remote,
                decoded.Text,
                session,
                fs,
                decoded.Metadata,
                FormatSessionLabel(session)));
        }
        catch (OperationCanceledException)
        {
            Log.Info($"取消打开远端文件 {remote}（会话已切换或断开）", "editor");
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            Log.Info($"取消打开远端文件 {remote}（关闭 SFTP 后退出）", "editor");
        }
        catch (Exception ex)
        {
            Log.Error($"打开远端文件失败 {remote}: {ex.Message}", "editor");
            StatusLabel.Text = "打开失败: " + ex.Message;
        }
    }

    public async Task SaveRemoteFile(RemoteEditDocument doc, string text, Action<string?> done, System.Threading.CancellationToken cancellationToken = default)
    {
        var (targetFs, guardError) = RemoteEditTargetGuard.ResolveSaveTarget(
            doc.Session,
            doc.RemoteFs,
            doc.Session is { Connected: true },
            doc.RemoteFs.Connected,
            _session,
            _remoteFs,
            _remoteFs is { Connected: true },
            doc.SessionLabel);
        if (guardError != null || targetFs == null)
        {
            var reason = guardError ?? "远端未连接";
            Log.Warn($"阻止跨会话/失效保存 {doc.RemotePath}: {reason}", "editor");
            done(reason);
            return;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var encodedBytes = RemoteTextEncoding.Encode(text, doc.EncodingInfo);
            var store = new RemoteFsAtomicStore(targetFs);
            await Task.Run(() => RemoteFileOverwrite.SaveBytes(store, doc.RemotePath, encodedBytes, cancellationToken), cancellationToken);
            done(null);

            if (ReferenceEquals(_session, doc.Session)
                && ReferenceEquals(_remoteFs, targetFs)
                && string.Equals(RemoteParent(doc.RemotePath), _remoteDir, StringComparison.Ordinal))
            {
                RefreshRemoteDetail(_remoteDir);
            }
        }
        catch (Exception ex)
        {
            done(ex.Message);
        }
    }

    private static string FormatSessionLabel(TerminalSession? session)
    {
        if (session == null) return "未知会话";
        var display = session.SourceHost?.Display;
        if (!string.IsNullOrWhiteSpace(display)) return display;
        return $"{session.HostUser()}@{session.HostName}:{session.HostPort()}";
    }

    // =====================================================================
    // 坞行按钮驱动的公开操作
    // =====================================================================
    public void GoUp()
    {
        if (_remoteDir == "/") return;
        EnterDirectory(RemoteParent(_remoteDir));
    }

    public void Refresh()
    {
        if (!_localHidden) RunSftpUiTask(LoadLocal(_localDir), "刷新本地目录");
        RefreshRemoteDetail(_remoteDir);
    }

    private RemoteDirectoryRefreshCoordinator.OperationSnapshot CaptureOperationSnapshot() =>
        new(_session, _remoteFs, _connectEpoch.Current, _remoteDir);

    private bool IsSnapshotStillActive(RemoteDirectoryRefreshCoordinator.OperationSnapshot snap) =>
        RemoteDirectoryRefreshCoordinator.CanExecuteOperation(
            snap,
            _session,
            _remoteFs,
            _connectEpoch.Current,
            _remoteDir,
            _remoteFs is { Connected: true });

    public async Task Mkdir()
    {
        var fs = _remoteFs;
        if (fs is not { Connected: true }) return;
        var snap = CaptureOperationSnapshot();
        var requested = Prompt("新建远端目录名：");
        if (requested == null) return;
        if (!RemoteFileName.TryNormalize(requested, out var name, out var error))
        {
            StatusLabel.Text = error;
            return;
        }
        if (!IsSnapshotStillActive(snap))
        {
            StatusLabel.Text = "目录或会话已切换，新建目录已取消";
            return;
        }
        try
        {
            await Task.Run(() => fs.MakeDirectory(JoinRemote(snap.Directory, name)));
            if (IsSnapshotStillActive(snap))
                RefreshRemoteDetail(snap.Directory);
        }
        catch (Exception ex) { StatusLabel.Text = "新建失败: " + ex.Message; }
    }

    public async Task NewFile()
    {
        var fs = _remoteFs;
        if (fs is not { Connected: true })
        {
            StatusLabel.Text = "请先连接远端";
            return;
        }

        var snap = CaptureOperationSnapshot();
        var requested = Prompt("新建远端文件名：");
        if (requested == null) return;
        if (!RemoteFileName.TryNormalize(requested, out var name, out var error))
        {
            StatusLabel.Text = error;
            return;
        }
        if (!IsSnapshotStillActive(snap))
        {
            StatusLabel.Text = "目录或会话已切换，新建文件已取消";
            return;
        }

        try
        {
            await Task.Run(() => fs.CreateEmptyFile(JoinRemote(snap.Directory, name)));
            if (!IsSnapshotStillActive(snap)) return;
            await LoadRemoteDetail(snap.Directory);
            if (!IsSnapshotStillActive(snap)) return;
            var created = _remoteEntries.FirstOrDefault(row => !row.IsDir && row.Name == name);
            if (created != null)
            {
                RemoteList.SelectedItem = created;
                RemoteList.ScrollIntoView(created);
                BeginOpenRemoteFileForEdit(created);
            }
        }
        catch (Exception ex)
        {
            StatusLabel.Text = "新建文件失败: " + ex.Message;
        }
    }

    /// <summary>右键/键盘 Delete 目标条目：优先当前多选（⌘/Shift 多选，对齐 mac 版 §5）。</summary>
    private List<FsRow> TargetRemoteRows() => RemoteList.SelectedItems.Cast<FsRow>().ToList();

    public async Task Delete()
    {
        var fs = _remoteFs;
        if (fs is not { Connected: true }) return;
        var rows = TargetRemoteRows();
        if (rows.Count == 0) return;
        var snap = CaptureOperationSnapshot();
        var preview = string.Join("\n", rows.Take(6).Select(r => r.Name));
        if (MessageBox.Show($"删除 {rows.Count} 项？\n{preview}", "NexShell", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        if (!IsSnapshotStillActive(snap))
        {
            StatusLabel.Text = "目录或会话已切换，已取消删除";
            return;
        }

        List<FsRow> nonEmptyDirectories;
        try
        {
            nonEmptyDirectories = await Task.Run(() => rows
                .Where(r => r.IsDir && fs.ListDirectory(JoinRemote(snap.Directory, r.Name)).Count != 0)
                .ToList());
        }
        catch (Exception ex)
        {
            StatusLabel.Text = "无法确认目录内容，已取消删除: " + ex.Message;
            return;
        }

        if (!IsSnapshotStillActive(snap))
        {
            StatusLabel.Text = "目录或会话已切换，已取消删除";
            return;
        }

        if (nonEmptyDirectories.Count != 0)
        {
            var directoryPreview = string.Join("\n", nonEmptyDirectories.Take(6).Select(r => r.Name));
            var result = MessageBox.Show(
                $"以下目录不为空：\n{directoryPreview}\n\n递归删除将永久删除其中的全部内容。是否继续？",
                "确认递归删除", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes) return;
            if (!IsSnapshotStillActive(snap))
            {
                StatusLabel.Text = "目录或会话已切换，已取消删除";
                return;
            }
        }

        var recursivePaths = nonEmptyDirectories
            .Select(r => JoinRemote(snap.Directory, r.Name))
            .ToHashSet(StringComparer.Ordinal);
        var failures = await Task.Run(() =>
        {
            var errors = new List<string>();
            foreach (var r in rows)
            {
                var path = JoinRemote(snap.Directory, r.Name);
                try
                {
                    if (r.IsDir && recursivePaths.Contains(path)) DeleteDirectoryRecursive(fs, path);
                    else fs.Delete(path, r.IsDir);
                }
                catch (Exception ex) { errors.Add($"{r.Name}: {ex.Message}"); }
            }
            return errors;
        });
        if (IsSnapshotStillActive(snap))
            await LoadRemoteDetail(snap.Directory);
        StatusLabel.Text = failures.Count == 0
            ? "删除完成"
            : "删除失败: " + string.Join("；", failures.Take(3));
    }

    /// <summary>仅在用户二次确认非空目录后调用。逐层列举并删除，复用所有远端后端的基础删除语义。</summary>
    private static void DeleteDirectoryRecursive(IRemoteFs fs, string path)
    {
        foreach (var entry in fs.ListDirectory(path))
        {
            var childPath = JoinRemote(path, entry.Name);
            if (entry.IsDir && !entry.IsLink) DeleteDirectoryRecursive(fs, childPath);
            else fs.Delete(childPath, isDir: false);
        }
        fs.Delete(path, isDir: true);
    }

    public async Task Rename()
    {
        var fs = _remoteFs;
        if (fs is not { Connected: true }) return;
        var rows = TargetRemoteRows();
        if (rows.Count == 0) return;
        var snap = CaptureOperationSnapshot();
        var r = rows[0];
        var requested = Prompt($"重命名\"{r.Name}\"为：", r.Name);
        if (requested == null) return;
        if (!RemoteFileName.TryNormalize(requested, out var name, out var error))
        {
            StatusLabel.Text = error;
            return;
        }
        if (name == r.Name) return;
        if (!IsSnapshotStillActive(snap))
        {
            StatusLabel.Text = "目录或会话已切换，已取消重命名";
            return;
        }
        try
        {
            await Task.Run(() => fs.Rename(JoinRemote(snap.Directory, r.Name), JoinRemote(snap.Directory, name)));
            if (IsSnapshotStillActive(snap))
                RefreshRemoteDetail(snap.Directory);
        }
        catch (Exception ex) { StatusLabel.Text = "重命名失败: " + ex.Message; }
    }

    /// <summary>右键"复制路径"：多选则用空格拼接各自完整路径。</summary>
    public void CopyPath()
    {
        var rows = TargetRemoteRows();
        var text = rows.Count == 0 ? _remoteDir : string.Join(" ", rows.Select(r => JoinRemote(_remoteDir, r.Name)));
        try { Clipboard.SetText(text); } catch { /* 剪贴板偶发占用，忽略 */ }
        StatusLabel.Text = "已复制路径";
    }

    /// <summary>右键"插入命令框"：交给 MainWindow 订阅的 OnInsertToCommand 写入命令输入框。</summary>
    public void InsertToCommand()
    {
        var rows = TargetRemoteRows();
        var text = rows.Count == 0 ? _remoteDir : string.Join(" ", rows.Select(r => JoinRemote(_remoteDir, r.Name)));
        OnInsertToCommand?.Invoke(text);
    }

    /// <summary>右键"打开 / 进入"：目录则导航进入，文件则走编辑器打开路径。</summary>
    private void CtxOpenAction()
    {
        var rows = TargetRemoteRows();
        if (rows.Count == 0) return;
        var r = rows[0];
        if (r.IsDir) EnterDirectory(JoinRemote(_remoteDir, r.Name));
        else BeginOpenRemoteFileForEdit(r);
    }

    /// <summary>上传：单个小文件直传；多选 / 目录 / ≥8MB 走本地打包 → 上传 → 远端解压（对齐 mac native-102）。</summary>
    public void Upload()
    {
        if (_remoteFs is not { Connected: true }) { StatusLabel.Text = "请先连接远端"; return; }
        // 本地栏已选（可多选/含目录）→ 用之；否则弹文件选择器（Windows 原生对话框不支持文件+目录混选，仅单/多文件）。
        var paths = new List<string>();
        if (!_localHidden)
            paths = LocalList.SelectedItems.Cast<FsRow>().Select(r => Path.Combine(_localDir, r.Name)).ToList();
        if (paths.Count == 0)
        {
            var dlg = new OpenFileDialog { Multiselect = true };
            if (dlg.ShowDialog() != true) return;
            paths = dlg.FileNames.ToList();
        }
        UploadItems(paths);
    }

    /// <summary>上传一组本地路径（拖拽/选择共用）。文件/目录均可。
    /// 打包开 + 多项/目录/≥8MB → tar；否则逐项直传（目录跳过并提示，对齐 mac）。</summary>
    public void UploadItems(List<string> paths)
    {
        if (_remoteFs is not { Connected: true } fs || paths.Count == 0) return;
        bool autoNeed = paths.Count > 1 || paths.Any(p =>
        {
            if (Directory.Exists(p)) return true;
            try { return new FileInfo(p).Length >= SftpTransfer.PackThreshold; } catch { return false; }
        });
        // 打包传输关：全部直传；开：多项/目录/大文件走 tar
        var needPack = PackTransferEnabled && autoNeed;
        if (!needPack)
        {
            RunSftpUiTask(UploadDirect(paths, fs), "文件直传上传");
            return;
        }
        if (ExecRunner == null) { StatusLabel.Text = "需要 SSH 会话才能打包上传"; return; }
        RunSftpUiTask(UploadItemsPackedAsync(paths), "打包上传");
    }

    /// <summary>关闭打包时：逐项直传上传（目录跳过并提示）。</summary>
    private async Task UploadDirect(List<string> paths, IRemoteFs fs)
    {
        var snap = CaptureOperationSnapshot();
        var skippedDirs = 0;
        var uploaded = 0;
        try
        {
            foreach (var one in paths)
            {
                if (!IsSnapshotStillActive(snap))
                {
                    StatusLabel.Text = "目录或会话已切换，上传已停止";
                    return;
                }
                if (Directory.Exists(one)) { skippedDirs++; continue; }
                if (!File.Exists(one)) continue;
                var remote = ResolveUploadDestination(fs, JoinRemote(snap.Directory, Path.GetFileName(one)));
                if (!IsSnapshotStillActive(snap))
                {
                    StatusLabel.Text = "目录或会话已切换，上传已取消";
                    return;
                }
                if (remote == null) continue;
                if (await UploadSingleDirectAsync(one, remote, remote + ".nexshell.part." + Guid.NewGuid().ToString("N"), fs)) uploaded++;
            }
            StatusLabel.Text = skippedDirs > 0
                ? $"直传完成（{skippedDirs} 个目录已跳过，请开启「打包传输」）"
                : (uploaded > 0 ? "上传完成" : "无可上传文件");
        }
        catch (Exception ex)
        {
            Log.Error("直传上传失败: " + ex.Message, "sftp");
            StatusLabel.Text = "上传失败: " + ex.Message;
        }
        finally
        {
            if (uploaded > 0 && IsSnapshotStillActive(snap)) RefreshRemoteDetail(snap.Directory);
        }
    }

    private string? ResolveUploadDestination(IRemoteFs fs, string remote)
    {
        if (!fs.Exists(remote)) return remote;
        var choice = MessageBox.Show(Window.GetWindow(this)!, $"远端已存在完整文件：{Path.GetFileName(remote)}\n\n是 = 覆盖\n否 = 另存为\n取消 = 跳过此文件", "上传冲突", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        if (choice == MessageBoxResult.Cancel) return null;
        if (choice == MessageBoxResult.Yes) return remote;
        var slash = remote.LastIndexOf('/'); var dir = slash <= 0 ? "/" : remote[..slash];
        var name = remote[(slash + 1)..]; var baseName = Path.GetFileNameWithoutExtension(name); var ext = Path.GetExtension(name);
        for (var i = 1; ; i++) { var candidate = (dir == "/" ? "/" : dir + "/") + $"{baseName} ({i}){ext}"; if (!fs.Exists(candidate)) return candidate; }
    }

    private async Task<bool> UploadSingleDirectAsync(string local, string remote, string temp, IRemoteFs fs)
    {
        Guid taskId = Guid.Empty;
        var cancellation = fs.SupportsResumableTransfers ? new System.Threading.CancellationTokenSource() : null;
        try
        {
            var total = new FileInfo(local).Length;
            var offset = fs.SupportsResumableTransfers && fs.Exists(temp) ? Math.Min(fs.GetFileSize(temp), total) : 0;
            taskId = TransferTasks.Start(TransferTasks.Direction.Upload, Path.GetFileName(local), local, remote, total,
                () => Dispatcher.BeginInvoke(new Action(() => RunSftpUiTask(UploadSingleDirectAsync(local, remote, temp, fs), "重试上传"))), cancellation,
                cancellable: fs.SupportsResumableTransfers);
            TransferTasks.Report(taskId, offset);
            StatusLabel.Text = offset > 0 ? $"继续上传 {Path.GetFileName(local)} …" : $"上传 {Path.GetFileName(local)} …";
            await Task.Run(() =>
            {
                using var input = File.OpenRead(local);
                input.Position = offset;
                using var progress = new ProgressStream(input, n => TransferTasks.Report(taskId, n), offset);
                fs.UploadFile(progress, temp, offset, cancellation?.Token ?? default);
                RemoteFileOverwrite.ReplaceUploadedTemp(
                    new RemoteFsAtomicStore(fs),
                    temp,
                    remote,
                    cancellationToken: cancellation?.Token ?? default);
            });
            TransferTasks.Finish(taskId, true); return true;
        }
        catch (OperationCanceledException)
        {
            TransferTasks.FinishCancelled(taskId, "已取消；远端临时文件已保留，可继续"); StatusLabel.Text = "上传已取消；可继续或重新开始"; return false;
        }
        catch (Exception ex)
        {
            if (taskId != Guid.Empty) TransferTasks.Finish(taskId, false, ex.Message);
            // 失败必须尽力清掉远端 .part 临时文件；取消分支才保留，供同会话内续传。
            BestEffortDeleteRemote(fs, temp);
            StatusLabel.Text = "上传失败: " + ex.Message; Log.Error($"上传失败 {local}: {ex.Message}", "sftp"); return false;
        }
    }

    private async Task UploadItemsPackedAsync(List<string> paths)
    {
        var runner = ExecRunner;
        if (_remoteFs is not { Connected: true } fs || runner == null) return;
        var snap = CaptureOperationSnapshot();
        var st = SftpTransfer.Stamp();
        var localArchive = Path.Combine(Path.GetTempPath(), $"nexshell_up_{st}.tar.gz");
        var remoteArchive = $"/tmp/nexshell_up_{st}.tar.gz";
        var remoteStaging = $"/tmp/nexshell_up_stage_{st}";
        var cancellation = new System.Threading.CancellationTokenSource();
        var total = paths.Where(File.Exists).Sum(p => new FileInfo(p).Length);
        var taskId = TransferTasks.Start(TransferTasks.Direction.Upload, $"打包上传 {paths.Count} 项", string.Join(";", paths), snap.Directory, total,
            () => Dispatcher.BeginInvoke(new Action(() => RunSftpUiTask(UploadItemsPackedAsync(paths), "重试打包上传"))), cancellation,
            cancellable: fs.SupportsResumableTransfers);
        StatusLabel.Text = $"本地打包 {paths.Count} 项 …";
        Log.Info("智能打包上传 " + string.Join(", ", paths.Select(Path.GetFileName)), "sftp");
        string? err;
        try { err = await SftpTransfer.PackLocalAsync(localArchive, paths, cancellation.Token); }
        catch (OperationCanceledException) { TransferTasks.FinishCancelled(taskId); TryDelete(localArchive); StatusLabel.Text = "打包上传已取消"; return; }
        if (err != null) { TransferTasks.Finish(taskId, false, err); Log.Error("本地打包失败: " + err, "sftp"); StatusLabel.Text = "打包失败: " + err; return; }
        try
        {
            StatusLabel.Text = "上传压缩包 …";
            await Task.Run(() =>
            {
                using var localFs = File.OpenRead(localArchive);
                using var progress = new ProgressStream(localFs, n => TransferTasks.Report(taskId, n));
                fs.UploadFile(progress, remoteArchive, cancellationToken: cancellation.Token);
            }, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) { TransferTasks.FinishCancelled(taskId, "已取消；远端临时包将尽力清理"); ObserveRemoteCleanup($"rm -f {SftpTransfer.Quote(remoteArchive)}"); TryDelete(localArchive); StatusLabel.Text = "打包上传已取消"; return; }
        catch (Exception ex)
        {
            TransferTasks.Finish(taskId, false, ex.Message);
            Log.Error("压缩包上传失败: " + ex.Message, "sftp");
            StatusLabel.Text = "上传失败: " + ex.Message;
            TryDelete(localArchive);
            ObserveRemoteCleanup($"rm -f {SftpTransfer.Quote(remoteArchive)}");   // 失败不留远端临时包
            return;
        }
        TryDelete(localArchive);
        // 取消/会话切换必须在发起远端解压之前判定，不能等解压跑完才标 Cancelled。
        if (cancellation.IsCancellationRequested)
        {
            TransferTasks.FinishCancelled(taskId, "已取消；远端临时包将尽力清理");
            ObserveRemoteCleanup($"rm -f {SftpTransfer.Quote(remoteArchive)}");
            StatusLabel.Text = "打包上传已取消";
            return;
        }
        if (!ReferenceEquals(_session, snap.Session) || !ReferenceEquals(_remoteFs, snap.RemoteFs) || !_connectEpoch.IsCurrent(snap.ConnectionGen))
        {
            TransferTasks.FinishCancelled(taskId, "会话已切换，已阻止远端解压");
            ObserveRemoteCleanup($"rm -f {SftpTransfer.Quote(remoteArchive)}");
            StatusLabel.Text = "会话已切换，打包上传已取消";
            return;
        }
        string outp;
        try
        {
            outp = await ExecWithCancellation(
                runner, SftpTransfer.ExtractStagedCommand(remoteArchive, snap.Directory, remoteStaging), cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            TransferTasks.FinishCancelled(taskId, "已取消；远端临时资源将尽力清理");
            ObserveRemoteCleanup($"rm -rf {SftpTransfer.Quote(remoteStaging)} {SftpTransfer.Quote(remoteArchive)}");
            StatusLabel.Text = "打包上传已取消";
            return;
        }
        var (rc, msg) = SftpTransfer.ParseRemoteRC(outp);
        if (rc != 0)
        {
            Log.Error($"远端解压失败 rc={rc}: {msg}", "sftp");
            StatusLabel.Text = string.IsNullOrWhiteSpace(msg) ? $"远端解压失败 (rc={rc})" : "远端解压: " + msg;
        }
        else
        {
            var skipped = outp.Split('\n').Count(x => x.StartsWith("SKIP:", StringComparison.Ordinal));
            StatusLabel.Text = skipped > 0 ? $"已上传；{skipped} 项因冲突跳过" : $"已上传并解压 {paths.Count} 项";
            Log.Info("打包上传完成 → " + snap.Directory, "sftp");
        }
        TransferTasks.Finish(taskId, rc == 0, rc == 0 ? "" : msg);
        if (IsSnapshotStillActive(snap))
            RefreshRemoteDetail(snap.Directory);
    }

    /// <summary>下载：打包开且（多选/目录/≥8MB）走远端 tar；否则逐项直传（对齐 mac）。</summary>
    public void Download()
    {
        if (_remoteFs is not { Connected: true } fs) { StatusLabel.Text = "请先连接远端"; return; }
        var rows = TargetRemoteRows();
        if (rows.Count == 0) { StatusLabel.Text = "请选择远端文件"; return; }
        var destDir = _localHidden
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads"
            : _localDir;

        var needPack = PackTransferEnabled && SftpTransfer.ShouldPack(rows.Count, rows[0].IsDir, rows[0].Size);
        if (!needPack)
        {
            RunSftpUiTask(DownloadDirect(rows, destDir, fs), "文件直传下载");
            return;
        }
        if (ExecRunner == null) { StatusLabel.Text = "需要 SSH 会话才能打包下载"; return; }
        RunSftpUiTask(PackedDownloadAsync(rows, destDir), "打包下载");
    }

    /// <summary>关闭打包时：逐项直传下载（目录跳过并提示）。</summary>
    private async Task DownloadDirect(List<FsRow> rows, string destDir, IRemoteFs fs)
    {
        var skippedDirs = 0;
        var downloaded = 0;
        try
        {
            Directory.CreateDirectory(destDir);
            foreach (var r in rows)
            {
                if (r.IsDir)
                {
                    skippedDirs++;
                    continue;
                }
                var local = ResolveDownloadDestination(destDir, r.Name);
                if (local == null) continue;
                if (await DownloadSingleDirectAsync(r, local, fs)) downloaded++;
            }
            StatusLabel.Text = skippedDirs > 0
                ? $"直传完成（{skippedDirs} 个目录已跳过，请开启「打包传输」）"
                : (downloaded > 0 ? $"下载完成: {destDir}" : "无可下载文件");
        }
        catch (Exception ex)
        {
            Log.Error("直传下载失败: " + ex.Message, "sftp");
            StatusLabel.Text = "下载失败: " + ex.Message;
        }
        finally
        {
            if (downloaded > 0 && !_localHidden) RunSftpUiTask(LoadLocal(_localDir), "刷新本地目录");
        }
    }

    /// <summary>保留完整同名文件，只有用户显式选择覆盖才替换；另存为自动生成不冲突文件名。</summary>
    private string? ResolveDownloadDestination(string destDir, string name)
    {
        var local = Path.Combine(destDir, name);
        if (!File.Exists(local)) return local;
        var choice = MessageBox.Show(Window.GetWindow(this)!,
            $"本地已存在完整文件：{name}\n\n是 = 覆盖\n否 = 另存为\n取消 = 跳过此文件",
            "下载冲突", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        if (choice == MessageBoxResult.Cancel) return null;
        if (choice == MessageBoxResult.Yes) return local;
        var baseName = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (var i = 1; ; i++)
        {
            var candidate = Path.Combine(destDir, $"{baseName} ({i}){ext}");
            if (!File.Exists(candidate) && !File.Exists(candidate + ".nexshell.part")) return candidate;
        }
    }

    private async Task<bool> DownloadSingleDirectAsync(FsRow row, string local, IRemoteFs fs)
    {
        var remote = JoinRemote(_remoteDir, row.Name);
        var part = local + ".nexshell.part";
        var offset = fs.SupportsResumableTransfers && File.Exists(part) ? new FileInfo(part).Length : 0;
        if (offset > row.Size) offset = 0;
        var cancellation = new System.Threading.CancellationTokenSource();
        Guid taskId = Guid.Empty;
        try
        {
            taskId = TransferTasks.Start(
                TransferTasks.Direction.Download, row.Name, remote, local, row.Size,
                () => Dispatcher.BeginInvoke(new Action(() => RunSftpUiTask(DownloadSingleDirectAsync(row, local, fs), "重试下载"))), cancellation,
                cancellable: fs.SupportsResumableTransfers);
            TransferTasks.Report(taskId, offset);
            StatusLabel.Text = offset > 0 ? $"继续下载 {row.Name} …" : $"下载 {row.Name} …";
            Log.Info($"直传下载 {remote} → {part}", "sftp");
            await Task.Run(() =>
            {
                using (var output = new FileStream(part, offset > 0 ? FileMode.Open : FileMode.Create, FileAccess.Write, FileShare.None))
                using (var progress = new ProgressStream(output, n => TransferTasks.Report(taskId, n), offset))
                {
                    output.Position = offset;
                    fs.DownloadFile(remote, progress, offset, cancellation.Token);
                    progress.Flush();
                }
                File.Move(part, local, overwrite: true);
            });
            TransferTasks.Finish(taskId, ok: true);
            return true;
        }
        catch (OperationCanceledException)
        {
            if (taskId != Guid.Empty) TransferTasks.FinishCancelled(taskId);
            StatusLabel.Text = "下载已取消；可继续或重新开始";
            return false;
        }
        catch (Exception ex)
        {
            Log.Error($"下载失败 {row.Name}: {ex.Message}", "sftp");
            if (taskId != Guid.Empty) TransferTasks.Finish(taskId, ok: false, detail: ex.Message);
            StatusLabel.Text = "下载失败: " + ex.Message;
            return false;
        }
    }

    /// <summary>远端打包 → 下载 → 本地解压 → 两端清理。</summary>
    private async Task PackedDownloadAsync(List<FsRow> items, string destDir)
    {
        var runner = ExecRunner;
        if (_remoteFs is not { Connected: true } fs || runner == null) return;
        var st = SftpTransfer.Stamp();
        var remoteArchive = $"/tmp/nexshell_dl_{st}.tar.gz";
        var localArchive = Path.Combine(Path.GetTempPath(), $"nexshell_dl_{st}.tar.gz");
        var cancellation = new System.Threading.CancellationTokenSource();
        var taskId = TransferTasks.Start(TransferTasks.Direction.Download, $"打包下载 {items.Count} 项", _remoteDir, destDir, 0,
            () => Dispatcher.BeginInvoke(new Action(() => RunSftpUiTask(PackedDownloadAsync(items, destDir), "重试打包下载"))), cancellation,
            cancellable: fs.SupportsResumableTransfers);
        var paths = items.Select(r => JoinRemote(_remoteDir, r.Name)).ToList();
        StatusLabel.Text = $"远端打包 {items.Count} 项 …";
        Log.Info("智能打包下载 " + string.Join(", ", paths), "sftp");
        string out1;
        try
        {
            out1 = await ExecWithCancellation(runner, SftpTransfer.PackCommand(remoteArchive, paths), cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            TransferTasks.FinishCancelled(taskId, "已取消；远端临时包将尽力清理");
            ObserveRemoteCleanup($"rm -f {SftpTransfer.Quote(remoteArchive)}");
            StatusLabel.Text = "打包下载已取消";
            return;
        }
        var (packRc, packMsg) = SftpTransfer.ParseRemoteRC(out1);
        if (packRc != 0)
        {
            TransferTasks.Finish(taskId, false, packMsg);
            Log.Error($"远端打包失败 rc={packRc}: {packMsg}", "sftp");
            StatusLabel.Text = string.IsNullOrWhiteSpace(packMsg)
                ? $"远端打包失败 (rc={packRc})"
                : "打包失败: " + packMsg;
            ObserveRemoteCleanup($"rm -f {SftpTransfer.Quote(remoteArchive)}");
            return;
        }
        StatusLabel.Text = "下载压缩包 …";
        try
        {
            Directory.CreateDirectory(destDir);
            await Task.Run(() =>
            {
                using var localFs = File.Create(localArchive);
                fs.DownloadFile(remoteArchive, localFs, cancellationToken: cancellation.Token);
            }, cancellation.Token);
        }
        catch (OperationCanceledException) { TransferTasks.FinishCancelled(taskId, "已取消；远端临时包将尽力清理"); ObserveRemoteCleanup($"rm -f {SftpTransfer.Quote(remoteArchive)}"); TryDelete(localArchive); StatusLabel.Text = "打包下载已取消"; return; }
        catch (Exception ex)
        {
            TransferTasks.Finish(taskId, false, ex.Message);
            Log.Error($"打包下载失败: {ex.Message} 远端输出={out1}", "sftp");
            StatusLabel.Text = "下载失败: " + ex.Message;
            TryDelete(localArchive);
            ObserveRemoteCleanup($"rm -f {SftpTransfer.Quote(remoteArchive)}");
            return;
        }
        ObserveRemoteCleanup($"rm -f {SftpTransfer.Quote(remoteArchive)}");
        if (cancellation.IsCancellationRequested)
        {
            TransferTasks.FinishCancelled(taskId);
            TryDelete(localArchive);
            StatusLabel.Text = "打包下载已取消";
            return;
        }
        var staging = Path.Combine(Path.GetTempPath(), $"nexshell_dl_stage_{st}");
        Directory.CreateDirectory(staging);
        string? err;
        try { err = await SftpTransfer.ExtractLocalAsync(localArchive, staging, cancellation.Token); }
        catch (OperationCanceledException) { TransferTasks.FinishCancelled(taskId); TryDeleteDirectory(staging); TryDelete(localArchive); StatusLabel.Text = "打包下载已取消"; return; }
        var applied = false;
        if (err != null)
        {
            Log.Error("本地解压失败: " + err, "sftp");
            StatusLabel.Text = "解压失败: " + err;
        }
        else
        {
            applied = MoveStagedItems(staging, destDir);
            if (applied)
            {
                StatusLabel.Text = $"已下载并解压 {items.Count} 项 → {destDir}";
                Log.Info("打包下载完成 → " + destDir, "sftp");
                if (!_localHidden) RunSftpUiTask(LoadLocal(_localDir), "刷新本地目录");
            }
        }
        TransferTasks.Finish(taskId, err == null && applied, err ?? (applied ? "" : "用户取消了目标目录合并"));
        TryDeleteDirectory(staging);
        TryDelete(localArchive);
    }

    /// <summary>临时目录中的顶层条目逐项确认后才落入目标目录，避免 tar 直接覆盖现有内容。</summary>
    private bool MoveStagedItems(string staging, string destination)
    {
        foreach (var source in Directory.EnumerateFileSystemEntries(staging))
        {
            var target = Path.Combine(destination, Path.GetFileName(source));
            if (File.Exists(target) || Directory.Exists(target))
            {
                var choice = MessageBox.Show(Window.GetWindow(this)!, $"本地已存在：{Path.GetFileName(source)}\n\n是 = 覆盖\n否 = 跳过\n取消 = 取消整个打包下载", "解压冲突", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
                if (choice == MessageBoxResult.Cancel) return false;
                if (choice == MessageBoxResult.No) continue;
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true); else File.Delete(target);
            }
            SftpTransfer.MoveEntryWithCrossVolumeFallback(source, target);
        }
        return true;
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch { } }
    private static void TryDeleteDirectory(string path) { try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { } }

    /// <summary>为既有同步 SFTP/SCP 后端提供字节级进度，不改变其协议调用方式。</summary>
    private sealed class ProgressStream : Stream
    {
        private readonly Stream _inner;
        private readonly Action<long> _report;
        private long _transferred;

        public ProgressStream(Stream inner, Action<long> report, long initialTransferred = 0) { _inner = inner; _report = report; _transferred = initialTransferred; }
        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override void Flush() => _inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => _inner.SetLength(value);
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, count);
            if (read > 0) Report(read);
            return read;
        }
        public override void Write(byte[] buffer, int offset, int count)
        {
            _inner.Write(buffer, offset, count);
            if (count > 0) Report(count);
        }
        public override int Read(Span<byte> buffer)
        {
            var read = _inner.Read(buffer);
            if (read > 0) Report(read);
            return read;
        }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            _inner.Write(buffer);
            if (buffer.Length > 0) Report(buffer.Length);
        }
        protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
        private void Report(int amount) { _transferred += amount; _report(_transferred); }
    }

    public void ToggleLocal()
    {
        _localHidden = !_localHidden;
        ApplyLocalHidden();
        if (!_localHidden) RunSftpUiTask(LoadLocal(_localDir), "加载本地目录");
    }

    private void ApplyLocalHidden()
    {
        LocalCol.Width = new GridLength(_localHidden ? 0 : 220);
        // 同一列里两种模式二选一：文件表 或 对话面板
        LocalPanel.Visibility = _localHidden ? Visibility.Collapsed : Visibility.Visible;
        LocalSplitter.Visibility = _localHidden ? Visibility.Collapsed : Visibility.Visible;
    }


    // =====================================================================
    // 本地（默认隐藏）
    // =====================================================================
    private async Task LoadLocal(string dir)
    {
        try
        {
            var rows = await Task.Run(() =>
            {
                var di = new DirectoryInfo(dir);
                var result = new List<FsRow>();
                foreach (var d in di.GetDirectories().OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                    result.Add(new FsRow { Name = d.Name, IsDir = true });
                foreach (var f in di.GetFiles().OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                    result.Add(new FsRow { Name = f.Name, IsDir = false, Size = f.Length, Mtime = f.LastWriteTime });
                return (di.FullName, result);
            });
            _localDir = rows.FullName;
            LocalPathLabel.Text = _localDir;
            _localEntries = rows.result;
            LocalList.ItemsSource = rows.result;
        }
        catch (Exception ex) { StatusLabel.Text = "本地读取失败: " + ex.Message; }
    }

    private void LocalList_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (LocalList.SelectedItem is not FsRow r || !r.IsDir) return;
        RunSftpUiTask(LoadLocal(Path.Combine(_localDir, r.Name)), "打开本地目录");
    }

    // =====================================================================
    // 辅助
    // =====================================================================
    private static string JoinRemote(string dir, string name) => dir.EndsWith("/") ? dir + name : dir + "/" + name;
    private static string RemoteParent(string dir)
    {
        dir = dir.TrimEnd('/');
        var i = dir.LastIndexOf('/');
        return i <= 0 ? "/" : dir[..i];
    }
    private static string HumanSize(long n)
    {
        string[] u = { "B", "K", "M", "G", "T" };
        double v = n; int k = 0;
        while (v >= 1024 && k < u.Length - 1) { v /= 1024; k++; }
        return k == 0 ? $"{n}{u[0]}" : $"{v:0.#}{u[k]}";
    }
    private static string? Prompt(string message)
    {
        var win = new Window
        {

            Background = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["BrushBg"],
            Foreground = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["BrushText"],
            Title = "NexShell", Width = 320, Height = 140,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false
        };
        var sp = new StackPanel { Margin = new Thickness(12) };
        sp.Children.Add(new TextBlock { Text = message, Margin = new Thickness(0, 0, 0, 6) });
        var tb = new TextBox();
        sp.Children.Add(tb);
        var ok = new Button { Content = "确定", Width = 70, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true };
        string? result = null;
        ok.Click += (_, _) => { result = tb.Text; win.DialogResult = true; };
        sp.Children.Add(ok);
        win.Content = sp;
        tb.Focus();
        return win.ShowDialog() == true ? result : null;
    }

    /// <summary>带预填值的输入框（重命名用：光标默认选中扩展名前的部分，更贴近 Finder/资源管理器习惯）。</summary>
    private static string? Prompt(string message, string preset)
    {
        var win = new Window
        {

            Background = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["BrushBg"],
            Foreground = (System.Windows.Media.Brush)System.Windows.Application.Current.Resources["BrushText"],
            Title = "NexShell", Width = 320, Height = 140,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false
        };
        var sp = new StackPanel { Margin = new Thickness(12) };
        sp.Children.Add(new TextBlock { Text = message, Margin = new Thickness(0, 0, 0, 6) });
        var tb = new TextBox { Text = preset };
        sp.Children.Add(tb);
        var ok = new Button { Content = "确定", Width = 70, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true };
        string? result = null;
        ok.Click += (_, _) => { result = tb.Text; win.DialogResult = true; };
        sp.Children.Add(ok);
        win.Content = sp;
        var dot = preset.LastIndexOf('.');
        tb.Focus();
        tb.Select(0, dot > 0 ? dot : preset.Length);
        return win.ShowDialog() == true ? result : null;
    }

    // =====================================================================
    // 右键菜单 / 拖拽上传 / F5·F2·Delete 快捷键（对齐 mac UI/SFTPPanel.swift §5）
    // =====================================================================

    /// <summary>右键一个未被选中的行时，先把选择改成"仅该行"（保留已有多选时右键选区内某项的情况）。</summary>
    private void RemoteItem_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListViewItem { Content: FsRow } item && !item.IsSelected)
        {
            RemoteList.SelectedItems.Clear();
            item.IsSelected = true;
        }
    }

    private void RemoteList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.F5: Refresh(); e.Handled = true; break;
            case Key.F2: RunSftpUiTask(Rename(), "重命名"); e.Handled = true; break;
            case Key.Delete: RunSftpUiTask(Delete(), "删除"); e.Handled = true; break;
        }
    }

    private void CtxOpen_Click(object sender, RoutedEventArgs e) => CtxOpenAction();
    private void CtxDownload_Click(object sender, RoutedEventArgs e) => Download();
    private void CtxUpload_Click(object sender, RoutedEventArgs e) => Upload();
    private void CtxNewFile_Click(object sender, RoutedEventArgs e) => RunSftpUiTask(NewFile(), "新建文件");
    private void CtxMkdir_Click(object sender, RoutedEventArgs e) => RunSftpUiTask(Mkdir(), "新建目录");
    private void CtxRename_Click(object sender, RoutedEventArgs e) => RunSftpUiTask(Rename(), "重命名");
    private void CtxDelete_Click(object sender, RoutedEventArgs e) => RunSftpUiTask(Delete(), "删除");
    private void CtxChmod_Click(object sender, RoutedEventArgs e) => CtxChmod();
    private void CtxCopyPath_Click(object sender, RoutedEventArgs e) => CopyPath();
    private void CtxInsertToCommand_Click(object sender, RoutedEventArgs e) => InsertToCommand();
    private void CtxRefresh_Click(object sender, RoutedEventArgs e) => Refresh();

    /// <summary>右键「文件权限…」：对齐 mac ctxChmod → ChmodWindow。</summary>
    private void CtxChmod()
    {
        if (_remoteFs is not { Connected: true })
        {
            StatusLabel.Text = "请先连接远端";
            return;
        }
        var rows = TargetRemoteRows();
        if (rows.Count == 0)
        {
            StatusLabel.Text = "先选远端文件";
            return;
        }
        var snap = CaptureOperationSnapshot();
        var paths = rows.Select(r => JoinRemote(snap.Directory, r.Name)).ToList();
        // 优先使用远端真实权限（包含 0000）；仅未知属性时按文件 0644 / 目录 0755 回落
        var mode = rows[0].HasPerms
            ? rows[0].Perms
            : (rows[0].IsDir ? 0x1EDu : 0x1A4u);
        _chmodWindow ??= new UI.ChmodWindow();
        var owner = Window.GetWindow(this);
        _chmodWindow.Show(
            owner,
            paths,
            mode,
            ExecRunner,
            msg =>
            {
                if (!IsSnapshotStillActive(snap)) return;
                StatusLabel.Text = msg;
                RefreshRemoteDetail(snap.Directory);
            });
    }

    /// <summary>右键「✓ 打包传输」：切换开关并持久化（对齐 mac ctxTogglePackTransfer）。</summary>
    private void CtxTogglePackTransfer_Click(object sender, RoutedEventArgs e)
    {
        PackTransferEnabled = !PackTransferEnabled;
        RefreshPackTransferMenuHeader();
        StatusLabel.Text = PackTransferEnabled ? "已开启打包传输" : "已关闭打包传输（直传）";
        Log.Info("打包传输 → " + (PackTransferEnabled ? "开" : "关"), "sftp");
    }

    private void RefreshPackTransferMenuHeader()
    {
        if (CtxPackTransferItem != null)
            CtxPackTransferItem.Header = PackTransferEnabled ? "✓ 打包传输" : "打包传输";
        // IsCheckable 勾选态也同步（双保险，暗色主题下 ✓ 前缀更直观）
        if (CtxPackTransferItem != null)
        {
            CtxPackTransferItem.IsCheckable = true;
            CtxPackTransferItem.IsChecked = PackTransferEnabled;
        }
    }

    private void RemoteList_ContextMenuOpening(object sender, ContextMenuEventArgs e) =>
        RefreshPackTransferMenuHeader();

    /// <summary>拖文件到面板上传（对齐 mac draggingEntered/performDragOperation，暂不支持拖目录）。</summary>
    private void Panel_DragEnter(object sender, DragEventArgs e)
    {
        e.Effects = (_remoteFs is { Connected: true } && e.Data.GetDataPresent(DataFormats.FileDrop))
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>拖文件/目录到面板上传：走智能打包同一条路径（对齐 mac performDragOperation → uploadItems）。</summary>
    private void Panel_Drop(object sender, DragEventArgs e)
    {
        if (_remoteFs is not { Connected: true } || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var files = ((string[])e.Data.GetData(DataFormats.FileDrop)!).ToList();
        if (files.Count == 0) return;
        Log.Info("拖拽上传 " + string.Join(", ", files.Select(Path.GetFileName)), "sftp");
        UploadItems(files);
    }

    /// <summary>面板释放：断开 SFTP。</summary>
    public void Cleanup() => RunSftpUiTask(CleanupAsync(), "清理 SFTP 连接");
}

public sealed class FsRow
{
    public string Name { get; set; } = "";
    public bool IsDir { get; set; }
    public bool IsLink { get; set; }
    public long Size { get; set; }
    public DateTime Mtime { get; set; }
    public uint Perms { get; set; }
    public bool HasPerms { get; set; }
    public string Icon => IsDir ? "📁" : (IsLink ? "🔗" : "📄");
    public string SizeText => IsDir ? "" : HumanSize(Size);
    public string TypeText => IsDir ? "目录" : (IsLink ? "链接" : "文件");
    public string TimeText => Mtime.Year <= 1971 ? "" : Mtime.ToString("yyyy/MM/dd HH:mm");

    private static string HumanSize(long n)
    {
        if (n < 1024) return $"{n} B";
        if (n < 1_048_576) return $"{n / 1024.0:F1} KB";
        if (n < 1_073_741_824) return $"{n / 1_048_576.0:F1} MB";
        return $"{n / 1_073_741_824.0:F1} GB";
    }
}
