using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexShell.Monitor;

namespace NexShell.UI;

/// <summary>
/// 服务器监控仪表盘侧栏（对齐 mac UI/MonitorSidebar.swift）。
/// MainWindow 用一个 3 秒定时器执行 <see cref="MonitorCommand"/>，把输出交给 <see cref="Update"/> 解析展示。
/// Batch 34：无 sleep 1（客户端 jiffies Δ）、SetConnected/列表 dirty-check、冻结 brush。
/// </summary>
public partial class MonitorSidebar : UserControl
{
    public event Action? OnCopyIp;
    public event Action? OnSysInfo;

    // 网卡累计字节 → 速率：上一拍计数与时间戳（对齐 mac MonitorSidebar lastRx/lastTx）。
    private long _lastRx;
    private long _lastTx;
    private DateTime _lastNetAt;
    private bool _netInited;
    private string _lastNetIp = "";
    private string _lastSampledInterface = "\0";

    // 连接态 dirty
    private bool _connOn;
    private string _connIp = "\0"; // sentinel ≠ any real ip on first call
    private bool _connInited;

    // 列表 dirty（字符串全等则跳过 Clear+重建）
    private string _lastProcs = "\0";
    private string _lastDisks = "\0";
    private string _lastUptime = "\0";
    private string _lastLoad = "\0";
    private string _lastNetTitle = "\0";
    private string _lastPingTitle = "\0";
    private readonly List<string> _networkInterfaces = new();
    private bool _updatingNetworkInterfaces;
    private string? _selectedNetworkInterface;
    private const int MonitorIntervalSeconds = 3;
    private int _chartWindowSeconds = 180;

    public event Action? OnNetworkInterfaceChanged;

    /// <summary>当前选定的远端网卡；null 表示沿用自动选择。</summary>
    public string? SelectedNetworkInterface => _selectedNetworkInterface;

    // CPU jiffies 客户端差分（去掉远端 sleep 1）
    private long _cpuIdlePrev = -1;
    private long _cpuTotalPrev = -1;

    // 冻结行背景 / 前景，避免每 tick new SolidColorBrush
    private static readonly SolidColorBrush EvenRowBg;
    private static readonly SolidColorBrush OddRowBg;
    private static readonly SolidColorBrush MemFg;
    private static readonly SolidColorBrush CpuFg;
    private static readonly SolidColorBrush ConnOnBrush;
    private static readonly SolidColorBrush ConnOffBrush;
    static MonitorSidebar()
    {
        EvenRowBg = new SolidColorBrush(Color.FromArgb(12, 255, 255, 255)); EvenRowBg.Freeze();
        OddRowBg = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255)); OddRowBg.Freeze();
        MemFg = new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF)); MemFg.Freeze();
        CpuFg = new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)); CpuFg.Freeze();
        ConnOnBrush = new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58)); ConnOnBrush.Freeze();
        ConnOffBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)); ConnOffBrush.Freeze();
    }

    public MonitorSidebar()
    {
        InitializeComponent();
        CpuBar.Kind = MetricBar.BarKind.Cpu; CpuBar.SetLabel("CPU");
        MemBar.Kind = MetricBar.BarKind.Mem; MemBar.SetLabel("内存");
        SwapBar.Kind = MetricBar.BarKind.Swap; SwapBar.SetLabel("交换");
        NetChart.Clear();
        PingChart.Clear();
        NetInterfaceCombo.Items.Add("自动");
        NetInterfaceCombo.SelectedIndex = 0;
        ChartWindowCombo.SelectedIndex = 1;
        SetChartWindow(_chartWindowSeconds);
    }

    private void CopyIp_Click(object sender, RoutedEventArgs e) => OnCopyIp?.Invoke();
    /// <summary>单击 IP 地址文本也复制（对齐用户：点 192.168.x.x 就该复制）。</summary>
    private void IpValue_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        OnCopyIp?.Invoke();
        e.Handled = true;
    }
    private void SysInfo_Click(object sender, RoutedEventArgs e) => OnSysInfo?.Invoke();
    private void ConnToggle_Click(object sender, RoutedEventArgs e) => OnToggleConnection?.Invoke();

    /// <summary>点状态行的按钮：已连接 → 手动断开；已断开 → 重连。</summary>
    public event Action? OnToggleConnection;

    public void SetConnected(bool on, string ip)
    {
        ip ??= "";
        // 每 tick 调一次：无变化直接 return，避免刷 brush/Text
        if (_connInited && on == _connOn && ip == _connIp) return;
        _connInited = true;
        _connOn = on;
        _connIp = ip;

        ConnDot.Fill = on ? ConnOnBrush : ConnOffBrush;
        ConnText.Text = on ? "已连接" : "已断开";
        ConnToggleBtn.Content = on ? "断开" : "连接";
        IpValue.Text = string.IsNullOrEmpty(ip) ? "-" : ip;
        if (!on) ResetMetrics();
    }

    /// <summary>
    /// 清空当前监控基线与图表（断开或切换会话标签时调用，避免跨主机混算/串图）。
    /// 切签时必须保留用户已选网卡：新主机的轮询会在该网卡不存在时自然回落到「自动」。
    /// </summary>
    public void ResetMetrics(bool preserveNetworkSelection = false)
    {
        UptimeValue.Text = "-"; LoadValue.Text = "-";
        CpuBar.SetValue(0, ""); MemBar.SetValue(0, ""); SwapBar.SetValue(0, "");
        ProcBody.Children.Clear(); DiskBody.Children.Clear();
        NetTitle.Text = "-";
        PingTitle.Text = "延迟 -";
        _netInited = false;
        _lastRx = _lastTx = 0;
        _lastNetAt = DateTime.MinValue;
        _lastNetIp = "";
        _lastSampledInterface = "\0";
        _lastProcs = _lastDisks = "\0";
        _lastUptime = _lastLoad = "\0";
        _lastNetTitle = _lastPingTitle = "\0";
        _cpuIdlePrev = _cpuTotalPrev = -1;
        NetChart.Clear();
        PingChart.Clear();
        // 断开时清空网卡选择；切签只清基线，保留 W4a 已选网卡。
        if (!preserveNetworkSelection
            || NetworkInterfaceSelection.KeepIfAvailable(_selectedNetworkInterface, _networkInterfaces) == null)
        {
            UpdateNetworkInterfaces("");
        }
    }

    /// <summary>解析 KEY=value 文本(见 MonitorCommand 输出)并刷新各控件。</summary>
    public void Update(Dictionary<string, string> m)
    {
        var up = m.GetValueOrDefault("uptime", "-");
        if (up != _lastUptime) { UptimeValue.Text = up; _lastUptime = up; }
        var ld = m.GetValueOrDefault("load", "-");
        if (ld != _lastLoad) { LoadValue.Text = ld; _lastLoad = ld; }

        // CPU：优先远端固定 1 秒差分口径（cpu_busy，与系统信息一致）；回落旧客户端 jiffies 差分
        double cpuPct;
        if (double.TryParse(m.GetValueOrDefault("cpu_busy"), out var busy)
            && busy >= 0 && busy <= 100)
        {
            cpuPct = busy;
            _cpuIdlePrev = _cpuTotalPrev = -1;
        }
        else if (long.TryParse(m.GetValueOrDefault("cpu_idle"), out var idle)
            && long.TryParse(m.GetValueOrDefault("cpu_total"), out var total)
            && total > 0)
        {
            if (_cpuIdlePrev >= 0 && _cpuTotalPrev >= 0 && total > _cpuTotalPrev)
            {
                var di = idle - _cpuIdlePrev;
                var dt = total - _cpuTotalPrev;
                cpuPct = dt > 0 ? Math.Max(0, Math.Min(100, 100.0 - di * 100.0 / dt)) : 0;
            }
            else
            {
                // 首拍无差分：用瞬时 idle 占比粗估，下一拍就准
                cpuPct = Math.Max(0, Math.Min(100, 100.0 - idle * 100.0 / total));
            }
            _cpuIdlePrev = idle;
            _cpuTotalPrev = total;
        }
        else
        {
            cpuPct = ParseDouble(m.GetValueOrDefault("cpu"));
        }
        CpuBar.SetValue(cpuPct, "");

        if (m.TryGetValue("mem", out var mem)) { var (p, s) = SplitPct(mem); MemBar.SetValue(p, s); }
        if (m.TryGetValue("swap", out var sw)) { var (p, s) = SplitPct(sw); SwapBar.SetValue(p, s); }

        // 进程/磁盘：字符串未变则跳过 Clear+重建（每 tick 最大 UI 成本）
        var procsRaw = m.GetValueOrDefault("procs") ?? "";
        if (procsRaw != _lastProcs)
        {
            _lastProcs = procsRaw;
            ProcBody.Children.Clear();
            var procs = procsRaw.Split(';', StringSplitOptions.RemoveEmptyEntries).Take(5).ToList();
            for (int i = 0; i < procs.Count; i++)
            {
                var f = procs[i].Split('|');
                if (f.Length >= 3) ProcBody.Children.Add(ProcRow(f[0], f[1], f[2], i % 2 == 1));
            }
        }

        var disksRaw = m.GetValueOrDefault("disks") ?? "";
        if (disksRaw != _lastDisks)
        {
            _lastDisks = disksRaw;
            DiskBody.Children.Clear();
            var disks = disksRaw.Split(';', StringSplitOptions.RemoveEmptyEntries).Take(6).ToList();
            for (int i = 0; i < disks.Count; i++)
            {
                var f = disks[i].Split('|');
                if (f.Length >= 3) DiskBody.Children.Add(DiskRow(f[0], $"{f[1]}/{f[2]}", i % 2 == 1));
            }
        }

        UpdateNetworkInterfaces(m.GetValueOrDefault("netifs") ?? "");

        // 网络：iface + 实时上下行。netrx/nettx 为 /proc/net/dev 累计字节，速率 = Δbytes/Δt。
        var iface = m.GetValueOrDefault("netif", "-");
        if (iface != _lastSampledInterface)
        {
            _lastSampledInterface = iface;
            ResetNetworkSeries();
        }
        var ipNow = IpValue.Text ?? "";
        if (ipNow != _lastNetIp)
        {
            _lastNetIp = ipNow;
            _netInited = false;
        }
        var hasRx = long.TryParse(m.GetValueOrDefault("netrx"), out var rx);
        var hasTx = long.TryParse(m.GetValueOrDefault("nettx"), out var tx);
        if (!hasRx || !hasTx)
        {
            // 兼容旧脚本只吐 netval（累计和）的情况：无法拆上下行，只推火花线。
            if (iface != _lastNetTitle)            NetTitle.Text = $"{iface}  ↑ 0 B/s  ↓ 0 B/s";
            if (double.TryParse(m.GetValueOrDefault("netval"), out var nvLegacy)) NetChart.Push(nvLegacy, 0);
        }
        else
        {
            var now = DateTime.UtcNow;
            double rxRate = 0, txRate = 0;
            bool hasRate = false;
            if (_netInited)
            {
                var dt = (now - _lastNetAt).TotalSeconds;
                if (dt > 0.2)
                {
                    rxRate = Math.Max(0, rx - _lastRx) / dt;
                    txRate = Math.Max(0, tx - _lastTx) / dt;
                    hasRate = true;
                }
            }
            _lastRx = rx; _lastTx = tx; _lastNetAt = now; _netInited = true;
            if (hasRate)
            {
                NetTitle.Text = $"{iface}  ↑ {FormatRate(txRate)}  ↓ {FormatRate(rxRate)}";
                NetChart.Push(rxRate, txRate);
            }
            else
            {
                NetTitle.Text = $"{iface}  ↑ 0 B/s  ↓ 0 B/s";
                NetChart.Push(0, 0);
            }
        }

        // 延：由 MainWindow 本地 TCP 测时推送，这里设默认值
        if (_lastPingTitle != "延迟 -") { PingTitle.Text = "延迟 -"; _lastPingTitle = "延迟 -"; }
    }

    public void PushPing(double ms)
    {
        Dispatcher.InvokeAsync(() =>
        {
            PingChart.Push(ms);
            PingTitle.Text = $"延迟 {ms:F1} ms";
        });
    }

    private void ChartWindow_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ChartWindowCombo.SelectedItem is ComboBoxItem { Tag: string seconds }
            && int.TryParse(seconds, out var value)) SetChartWindow(value);
    }

    private void SetChartWindow(int seconds)
    {
        _chartWindowSeconds = Math.Clamp(seconds, 60, 900);
        var samples = Math.Max(2, (int)Math.Ceiling(_chartWindowSeconds / (double)MonitorIntervalSeconds));
        NetChart.SetCapacity(samples);
        PingChart.SetCapacity(samples);
    }

    private void NetInterface_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingNetworkInterfaces) return;
        var selected = NetInterfaceCombo.SelectedItem as string;
        var next = string.IsNullOrWhiteSpace(selected) || selected == "自动" ? null : selected;
        if (next == _selectedNetworkInterface) return;
        _selectedNetworkInterface = next;
        ResetNetworkSeries();
        OnNetworkInterfaceChanged?.Invoke();
    }

    private void UpdateNetworkInterfaces(string raw)
    {
        var next = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(IsSafeInterfaceName).Distinct(StringComparer.Ordinal).ToList();
        if (_networkInterfaces.SequenceEqual(next)) return;

        _networkInterfaces.Clear();
        _networkInterfaces.AddRange(next);
        var selectionLost = NetworkInterfaceSelection.IsSelectionLost(_selectedNetworkInterface, next);
        if (selectionLost)
            _selectedNetworkInterface = null;

        _updatingNetworkInterfaces = true;
        try
        {
            NetInterfaceCombo.Items.Clear();
            NetInterfaceCombo.Items.Add("自动");
            foreach (var iface in _networkInterfaces) NetInterfaceCombo.Items.Add(iface);
            NetInterfaceCombo.SelectedItem = _selectedNetworkInterface ?? "自动";
        }
        finally { _updatingNetworkInterfaces = false; }
        if (selectionLost) ResetNetworkSeries();
    }

    private void ResetNetworkSeries()
    {
        _netInited = false;
        _lastRx = _lastTx = 0;
        _lastNetAt = DateTime.MinValue;
        _lastNetTitle = "\0";
        NetChart.Clear();
    }

    private static bool IsSafeInterfaceName(string name) =>
        MonitorScript.IsSafeInterfaceName(name);

    /// <summary>字节/秒 → 人类可读速率（B/s · KB/s · MB/s · GB/s）。</summary>
    private static string FormatRate(double bytesPerSec)
    {
        if (bytesPerSec < 0 || double.IsNaN(bytesPerSec) || double.IsInfinity(bytesPerSec)) return "0 B/s";
        var units = new[] { "B/s", "KB/s", "MB/s", "GB/s", "TB/s" };
        var v = bytesPerSec;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{v:0} B/s" : v < 10 ? $"{v:0.0} {units[i]}" : $"{v:0} {units[i]}";
    }

    private static double ParseDouble(string? s) => double.TryParse((s ?? "").Replace("%", ""), out var d) ? d : 0;
    private static (double, string) SplitPct(string s)
    {
        var f = s.Split('|');
        var p = double.TryParse(f.ElementAtOrDefault(0), out var d) ? d : 0;
        return (p, f.ElementAtOrDefault(1) ?? "");
    }

    private static UIElement ProcRow(string mem, string cpu, string cmd, bool even)
    {
        var row = new Grid { Height = 17, Background = even ? EvenRowBg : OddRowBg };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(65) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var mono = (FontFamily)Application.Current.Resources["FontMono"];
        var memT = new TextBlock { Text = mem, FontSize = 10, FontFamily = mono, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = MemFg };
        var cpuT = new TextBlock { Text = cpu, FontSize = 10, FontFamily = mono, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = CpuFg };
        Grid.SetColumn(cpuT, 1);
        var cmdT = new TextBlock { Text = cmd, FontSize = 10, FontFamily = mono, Margin = new Thickness(4, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = (Brush)Application.Current.Resources["BrushText"] };
        Grid.SetColumn(cmdT, 2);
        row.Children.Add(memT); row.Children.Add(cpuT); row.Children.Add(cmdT);
        return row;
    }

    private static UIElement DiskRow(string path, string sizeInfo, bool even)
    {
        var row = new Grid { Height = 17, Background = even ? EvenRowBg : OddRowBg };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0, GridUnitType.Auto) });
        var mono = (FontFamily)Application.Current.Resources["FontMono"];
        var text = (Brush)Application.Current.Resources["BrushText"];
        var pT = new TextBlock { Text = path, FontSize = 10, FontFamily = mono, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = text };
        var sT = new TextBlock { Text = sizeInfo, FontSize = 10, FontFamily = mono, Margin = new Thickness(4, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Foreground = text };
        Grid.SetColumn(sT, 1);
        row.Children.Add(pT); row.Children.Add(sT);
        return row;
    }

    /// <summary>默认采集自动选择的网卡；用户选择网卡时只覆写网络计数行，其他监控语义不变。</summary>
    public static string MonitorCommandFor(string? networkInterface) =>
        MonitorScript.MonitorCommandFor(networkInterface);

    /// <summary>解析 ===mon=== 之后的 KEY=value 输出行（对齐 mac parseMonitor）。</summary>
    public static Dictionary<string, string> ParseMonitor(string output) =>
        MonitorScript.ParseMonitor(output);
}
