using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NexShell;

/// <summary>
/// 备份选项对话框（菜单「云端同步 → 备份选项配置…」）。对齐 mac UI/BackupPanel.swift：
/// 默认全部关闭；7 个 provider 卡（名称+未配置徽章+说明+启用勾选+配置）；
/// 底部「导出本地包…/导入本地包…」+「取消/保存配置」。
/// </summary>
public partial class BackupWindow : Window
{
    private record Provider(string Id, string Name, string Desc, bool Implemented);

    private static readonly Provider[] Providers =
    {
        new("local",    "本地",        "导出/导入本机 JSON 备份包（hosts / 设置 / 快捷命令）", true),
        new("webdav",   "WebDAV",      "配置坚果云等 WebDAV 文件 URL 与应用密码，上传/恢复备份包", true),
        new("github",   "GitHub",      "尚未接入 GitHub API / OAuth", false),
        new("google",   "谷歌云盘",     "尚未接入 Google Drive API / OAuth", false),
        new("onedrive", "微软 OneDrive","尚未接入 Microsoft Graph / OneDrive", false),
        new("baidu",    "百度网盘",     "尚未接入百度网盘开放平台", false),
        new("quark",    "夸克网盘",     "尚未接入夸克开放能力", false),
    };

    private readonly Dictionary<string, CheckBox> _checks = new();

    /// <summary>已启用的 provider id 集合（Save 后回传给调用方持久化）。</summary>
    public HashSet<string> Enabled { get; private set; } = new();

    public Action? OnExport { get; set; }
    public Action? OnImport { get; set; }
    /// <summary>"webdav" 卡片的「配置」按钮 → 打开真正的 URL/用户名/应用密码设置窗口（MainWindow.WebdavConfigure）。</summary>
    public Action? OnConfigureWebDav { get; set; }

    public BackupWindow(HashSet<string> enabled)
    {
        InitializeComponent();
        // 只接受已实现的 provider：旧配置里残留的占位 id 不得在 UI 上变成「已启用」。
        Enabled = new HashSet<string>(enabled.Where(id => Store.BackupSettingsStore.ImplementedProviders.Contains(id)));
        foreach (var p in Providers) CardsPanel.Children.Add(BuildCard(p));
    }

    private UIElement BuildCard(Provider p)
    {
        var box = UI.Chips.Card();
        box.Width = 310; box.Margin = new Thickness(0, 0, 12, 12);

        var name = new TextBlock { Text = p.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = (Brush)Application.Current.Resources["BrushText"] };
        var badge = UI.Chips.Badge(p.Implemented ? "未配置" : "未接入");
        var top = new DockPanel();
        DockPanel.SetDock(badge, Dock.Right);
        top.Children.Add(badge); top.Children.Add(name);

        var desc = new TextBlock
        {
            Text = p.Desc, FontSize = 11.5, TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["BrushMuted"], Margin = new Thickness(0, 8, 0, 8)
        };

        var check = new CheckBox
        {
            Content = p.Implemented ? "启用" : "未接入（不可启用）",
            IsChecked = Enabled.Contains(p.Id),
            IsEnabled = p.Implemented,
            Foreground = (Brush)Application.Current.Resources["BrushText"]
        };
        check.Checked += (_, _) => Enabled.Add(p.Id);
        check.Unchecked += (_, _) => Enabled.Remove(p.Id);
        _checks[p.Id] = check;

        var cfgBtn = new Button
        {
            Content = p.Implemented ? "配置" : "未接入",
            IsEnabled = p.Implemented,
            Style = (Style)Application.Current.Resources["PillButton"],
            HorizontalAlignment = HorizontalAlignment.Right
        };
        if (!p.Implemented) cfgBtn.ToolTip = "此 provider 尚未接入真实 API，不能配置或启用";
        cfgBtn.Click += (_, _) => ConfigureProvider(p);

        var bottom = new DockPanel();
        DockPanel.SetDock(cfgBtn, Dock.Right);
        bottom.Children.Add(cfgBtn); bottom.Children.Add(check);

        var v = new StackPanel();
        v.Children.Add(top); v.Children.Add(desc); v.Children.Add(bottom);
        box.Child = v;
        return box;
    }

    private void ConfigureProvider(Provider p)
    {
        if (!p.Implemented) return;   // 占位 provider 的按钮已禁用，不再弹「填写凭据」的假配置窗
        if (p.Id == "webdav") { OnConfigureWebDav?.Invoke(); return; }
        MessageBox.Show(this, "本地备份无需凭据：用下方「导出/导入本地包」即可。",
            $"{p.Name} · 配置", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Export_Click(object sender, RoutedEventArgs e) => OnExport?.Invoke();
    private void Import_Click(object sender, RoutedEventArgs e) => OnImport?.Invoke();
    private void Cancel_Click(object sender, RoutedEventArgs e) { DialogResult = false; Close(); }
    private void Save_Click(object sender, RoutedEventArgs e) { DialogResult = true; Close(); }
}
