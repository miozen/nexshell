using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NexShell.Logging;
using NexShell.Monitor;

namespace NexShell.UI;

/// <summary>
/// 结构化系统信息弹窗：exec 一段采集命令，把 KEY=value 文本解析成卡片/表格展示。
/// 解析字段对齐 mac Monitor/SysInfoParser.swift；采集命令按远端 OS 自动分支
/// （Linux /proc、Darwin sw_vers/sysctl、Windows PowerShell），本机/Windows 用 <see cref="WindowsCommand"/>。
/// </summary>
public partial class SysInfoWindow : Window
{
    /// <summary>
    /// 采集命令（POSIX sh，busybox ash 安全：无 bashism/local/数组）。
    /// 按 <c>OS=`uname -s`</c> 自动分支：
    /// Linux → /proc；Darwin(macOS) → sw_vers/sysctl/vm_stat/top/df；
    /// Windows(MSYS/Cygwin 或无 uname) → 回落 powershell/systeminfo。
    /// 输出统一 KEY=value（表格类 net_row/disk_row 用 TAB 分隔），供 <see cref="SysInfoParser"/> 解析。
    /// 本机 Windows 会话 / 远端 Windows OpenSSH 请用 <see cref="WindowsCommand"/>。
    /// </summary>
    public static string Command => RemoteScripts.SysInfoPosixCommand;

    /// <summary>
    /// 本机 Windows 会话 / 远端 Windows OpenSSH 采集命令（PowerShell）。
    /// 输出 KEY=value 与 <see cref="Command"/> 一致，可直接喂给 <see cref="SysInfoParser"/>。
    /// </summary>
    public const string WindowsCommand = RemoteScripts.SysInfoWindowsCommand;

    /// <summary>
    /// 按会话/主机选择采集命令：本机或 Windows 远端用 PowerShell；其余走多 OS POSIX 脚本。
    /// </summary>
    public static string CommandFor(bool isLocal, string? osId) =>
        RemoteScripts.SysInfoCommandFor(isLocal, osId);

    /// <summary>拉取远端系统信息的回调（MainWindow 注入：ExecAsync(CommandFor(...))）。</summary>
    public Func<Task<string>>? OnRefresh;

    public SysInfoWindow()
    {
        InitializeComponent();
        ShowPlaceholder("采集中…");
    }

    private async void RefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        try { await Reload(); }
        catch (Exception ex) { MessageBox.Show(this, "刷新失败: " + ex.Message, "系统信息", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>调用方（MainWindow）在窗口打开后调用一次触发首次采集。</summary>
    public async Task Reload()
    {
        Log.Info("刷新系统信息", "ui");
        ShowPlaceholder("采集中…");
        if (OnRefresh == null) return;
        var text = await OnRefresh();
        Dispatcher.Invoke(() => ShowText(text));
    }

    private void ShowText(string text)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0)
        {
            ShowPlaceholder("采集失败或无输出");
            return;
        }
        // ExecAsync 的失败/超时/取消不是采集数据，不能喂给解析器显示成一堆 "-"。
        if (trimmed.StartsWith("执行失败", StringComparison.Ordinal)
            || trimmed.StartsWith("执行超时", StringComparison.Ordinal)
            || trimmed.StartsWith("执行取消", StringComparison.Ordinal))
        {
            ShowPlaceholder(trimmed);
            return;
        }
        var info = SysInfoParser.Parse(text!);
        BuildCards(info);
    }

    private void ShowPlaceholder(string text)
    {
        CardsPanel.Children.Clear();
        CardsPanel.Children.Add(new TextBlock
        {
            Text = text, FontSize = 13,
            Foreground = (Brush)Application.Current.Resources["BrushMuted"],
            Margin = new Thickness(4),
        });
    }

    // =====================================================================
    // 卡片构建
    // =====================================================================
    private void BuildCards(SysInfoParser.SysInfo info)
    {
        CardsPanel.Children.Clear();
        CardsPanel.Children.Add(BasicCard(info));
        CardsPanel.Children.Add(CpuCard(info));
        CardsPanel.Children.Add(MemCard(info));
        if (info.Net.Count > 0) CardsPanel.Children.Add(NetCard(info.Net));
        if (info.Disks.Count > 0) CardsPanel.Children.Add(DiskCard(info.Disks));
    }

    private static string Str(string? v) => string.IsNullOrEmpty(v) ? "-" : v;

    private Border Card(params UIElement[] children)
    {
        var stack = new StackPanel { Orientation = Orientation.Vertical };
        foreach (var c in children) stack.Children.Add(c);
        return new Border
        {
            Background = (Brush)Application.Current.Resources["BrushBg2"],
            BorderBrush = (Brush)Application.Current.Resources["BrushBorder"],
            BorderThickness = new Thickness(1),
            CornerRadius = (CornerRadius)Application.Current.Resources["RadiusMd"],
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 12),
            Child = stack,
        };
    }

    private TextBlock CardTitle(string text) => new()
    {
        Text = text, FontSize = 13, FontWeight = FontWeights.Bold,
        Foreground = (Brush)Application.Current.Resources["BrushText"],
        Margin = new Thickness(0, 0, 0, 6),
    };

    private UIElement LabelRow(string k, string v)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var kl = new TextBlock { Text = k, FontSize = 11.5, Foreground = (Brush)Application.Current.Resources["BrushMuted"] };
        var vl = new TextBlock
        {
            Text = v, FontSize = 11.5, FontFamily = (FontFamily)Application.Current.Resources["FontMono"],
            Foreground = (Brush)Application.Current.Resources["BrushText"], TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(kl, 0);
        Grid.SetColumn(vl, 1);
        row.Children.Add(kl); row.Children.Add(vl);
        return row;
    }

    private Border BasicCard(SysInfoParser.SysInfo info) => Card(
        CardTitle("基本"),
        LabelRow("主机名", Str(info.Hostname)),
        LabelRow("发行版", Str(info.Distro)),
        LabelRow("内核", Str(info.Kernel)),
        LabelRow("架构", Str(info.Arch)),
        LabelRow("运行时长", Str(info.Uptime)),
        LabelRow("负载", Str(info.Load)),
        LabelRow("主 IP", Str(info.Ip)));

    private Border CpuCard(SysInfoParser.SysInfo info)
    {
        var cpu = info.Cpu;
        var rows = new List<UIElement>
        {
            CardTitle("CPU"),
            LabelRow("型号", Str(cpu.Model)),
            LabelRow("核心数", cpu.Cores?.ToString() ?? "-"),
        };
        if (cpu.Mhz != null) rows.Add(LabelRow("频率", $"{cpu.Mhz} MHz"));
        if (cpu.Cache != null) rows.Add(LabelRow("缓存", cpu.Cache));
        if (cpu.Bogomips != null) rows.Add(LabelRow("BogoMIPS", cpu.Bogomips));
        if (cpu.BusyPct is { } busy)
        {
            var bar = new MetricBar { Kind = MetricBar.BarKind.Cpu, Margin = new Thickness(0, 4, 0, 4) };
            bar.SetLabel("CPU");
            bar.SetValue(busy, "");
            rows.Add(bar);
            var parts = new List<string>();
            if (cpu.UserPct is { } u) parts.Add($"用户 {u:0.0}%");
            if (cpu.SystemPct is { } s) parts.Add($"系统 {s:0.0}%");
            if (cpu.IdlePct is { } i) parts.Add($"空闲 {i:0.0}%");
            if (cpu.IowaitPct is { } w) parts.Add($"等待 {w:0.0}%");
            var detail = string.Join("  ", parts);
            if (!string.IsNullOrEmpty(detail))
                rows.Add(new TextBlock { Text = detail, FontSize = 10.5, FontFamily = (FontFamily)Application.Current.Resources["FontMono"], Foreground = (Brush)Application.Current.Resources["BrushMuted"] });
        }
        return Card(rows.ToArray());
    }

    private Border MemCard(SysInfoParser.SysInfo info)
    {
        var rows = new List<UIElement> { CardTitle("内存 · 交换") };
        if (info.MemPct is { } mp)
        {
            var bar = new MetricBar { Kind = MetricBar.BarKind.Mem, Margin = new Thickness(0, 2, 0, 4) };
            bar.SetLabel("内存"); bar.SetValue(mp, "");
            rows.Add(bar);
            rows.Add(LabelRow("内存", $"{info.MemUsedMb ?? 0} / {info.MemTotalMb ?? 0} MB"));
        }
        else rows.Add(LabelRow("内存", "-"));
        if (info.SwapPct is { } sp)
        {
            var bar = new MetricBar { Kind = MetricBar.BarKind.Swap, Margin = new Thickness(0, 6, 0, 4) };
            bar.SetLabel("交换"); bar.SetValue(sp, "");
            rows.Add(bar);
            rows.Add(LabelRow("交换", $"{info.SwapUsedMb ?? 0} / {info.SwapTotalMb ?? 0} MB"));
        }
        else rows.Add(LabelRow("交换", "-"));
        return Card(rows.ToArray());
    }

    private UIElement TableHeader(string[] cols, double[] widths)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
        for (int i = 0; i < cols.Length; i++)
            row.Children.Add(new TextBlock
            {
                Text = cols[i], Width = widths[i], FontSize = 10.5, FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)Application.Current.Resources["BrushMuted"],
            });
        return row;
    }

    private StackPanel TableRow(string[] cols, double[] widths)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
        for (int i = 0; i < cols.Length; i++)
            row.Children.Add(new TextBlock
            {
                Text = cols[i], Width = i < widths.Length ? widths[i] : 80, FontSize = 10.5,
                FontFamily = (FontFamily)Application.Current.Resources["FontMono"],
                Foreground = (Brush)Application.Current.Resources["BrushText"], TextTrimming = TextTrimming.CharacterEllipsis,
            });
        return row;
    }

    private Border NetCard(System.Collections.Generic.List<SysInfoParser.NetRow> rows)
    {
        var views = new List<UIElement>
        {
            CardTitle("网卡"),
            TableHeader(new[] { "网卡", "IP", "MAC", "收/发" }, new double[] { 70, 110, 130, 140 }),
        };
        foreach (var r in rows)
        {
            var rx = SysInfoParser.FormatBytes(r.RxBytes);
            var tx = SysInfoParser.FormatBytes(r.TxBytes);
            views.Add(TableRow(new[] { r.Name, Str(r.Ip), Str(r.Mac), $"{rx} / {tx}" }, new double[] { 70, 110, 130, 140 }));
        }
        return Card(views.ToArray());
    }

    private Border DiskCard(System.Collections.Generic.List<SysInfoParser.DiskRow> rows)
    {
        var views = new List<UIElement>
        {
            CardTitle("磁盘"),
            TableHeader(new[] { "挂载点", "容量", "已用", "可用", "使用率" }, new double[] { 140, 70, 70, 70, 110 }),
        };
        foreach (var r in rows)
        {
            var row = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 1, 0, 1) };
            var text = TableRow(new[] { r.Mount, Str(r.Size), Str(r.Used), Str(r.Avail) }, new double[] { 140, 70, 70, 70 });
            var bar = new MetricBar { Kind = MetricBar.BarKind.Disk, Width = 130 };
            bar.SetLabel(""); bar.SetValue(r.Pct ?? 0, "");
            row.Children.Add(text); row.Children.Add(bar);
            views.Add(row);
        }
        return Card(views.ToArray());
    }
}
