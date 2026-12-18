using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace NexShell.Diagnostics;

/// <summary>单会话快照。字段均为聚合值或脱敏后的事件，不含终端正文。</summary>
public sealed class SessionDiagnosticSnapshot
{
    public string SessionId { get; set; } = "";
    public int SessionEpoch { get; set; }
    public int ConnectionAttemptId { get; set; }
    public int PageEpoch { get; set; }
    public string Backend { get; set; } = "Unknown";
    public bool Connected { get; set; }
    public string LifecycleState { get; set; } = "Unknown";
    public string BrowserVersion { get; set; } = "未读取";
    public long InputQueueDepth { get; set; }
    public long InputQueuePeak { get; set; }
    public long OutputQueuedBytes { get; set; }
    public long OutputPeakBytes { get; set; }
    public long OutputDroppedBytes { get; set; }
    public Dictionary<string, long> Counters { get; set; } = new(StringComparer.Ordinal);
    public DiagnosticEvent[] RecentEvents { get; set; } = Array.Empty<DiagnosticEvent>();
    public long LastActivityMonoTimestamp { get; set; }
    /// <summary>NRP-R007：距最近一次网络活动的毫秒数（单调时钟）；0 表示未观测。</summary>
    public double NetworkIdleMilliseconds { get; set; }
    /// <summary>NRP-R007：半开诊断判定（Unknown/Active/SuspectedHalfOpen），仅供参考，不触发动作。</summary>
    public string HalfOpenStatus { get; set; } = "Unknown";
}

/// <summary>用户主动获取的整体诊断快照。</summary>
public sealed class DiagnosticSnapshot
{
    public string Kind { get; set; } = "nexshell-diagnostic-snapshot";
    public int Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public string AppVersion { get; set; } = "";
    public string DotNetVersion { get; set; } = "";
    public string OsVersion { get; set; } = "";
    public string WebView2SdkVersion { get; set; } = "1.0.3065.39";
    public string SshNetVersion { get; set; } = "";
    public string XtermVersion { get; set; } = "6.0.0（发布包字节比对确认）";
    public string Note { get; set; } = "仅含聚合计数与脱敏事件；不含命令、凭据、键盘/粘贴内容或终端正文。";
    public List<SessionDiagnosticSnapshot> Sessions { get; set; } = new();
}

/// <summary>
/// 把诊断快照写入本地受控目录并限制保留份数。写入失败静默降级，不抛出到 UI。
/// </summary>
public static class DiagnosticSnapshotWriter
{
    private const int MaxFiles = 5;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string DirectoryPath
    {
        get
        {
            try
            {
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (!string.IsNullOrWhiteSpace(appData))
                    return Path.Combine(appData, "NexShell", "diagnostics");
            }
            catch { /* 退化到临时目录 */ }
            try { return Path.Combine(Path.GetTempPath(), "NexShell", "diagnostics"); }
            catch { return "diagnostics"; }
        }
    }

    /// <summary>返回写入的完整路径；失败返回空字符串。directory 仅用于测试隔离，业务调用必须为 null。</summary>
    public static string Write(DiagnosticSnapshot snapshot, string? directory = null)
    {
        try
        {
            var dir = string.IsNullOrWhiteSpace(directory) ? DirectoryPath : directory!;
            Directory.CreateDirectory(dir);
            var name = "nexshell-diagnostic-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".json";
            var path = Path.Combine(dir, name);
            File.WriteAllText(path, JsonSerializer.Serialize(snapshot, JsonOptions));
            Trim(dir);
            return path;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void Trim(string dir)
    {
        try
        {
            var files = Directory.GetFiles(dir, "nexshell-diagnostic-*.json")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Skip(MaxFiles);
            foreach (var file in files)
            {
                try { File.Delete(file); } catch { /* 保留失败文件不影响本次快照 */ }
            }
        }
        catch { /* 清理失败不影响本次快照 */ }
    }
}
