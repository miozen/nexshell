using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace NexShell.Store;

/// <summary>
/// 备份「启用」开关的持久化（S2）。只保存真正可执行的 provider id；
/// 未接入的云端 provider 不允许通过配置文件「启用」后产生假成功。
/// </summary>
public static class BackupSettingsStore
{
    private const string FileName = "backup_settings.json";

    /// <summary>当前真正实现自动/半自动同步的 provider；其余仅在 UI 中作为占位展示。</summary>
    public static readonly string[] ImplementedProviders = { "local", "webdav" };

    /// <summary>全部展示过的 provider id，用于清理旧版本遗留的无效配置。</summary>
    public static readonly string[] KnownProviders =
        { "local", "webdav", "github", "google", "onedrive", "baidu", "quark" };

    private static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NexShell");

    private static string PathFor(string? directory) => System.IO.Path.Combine(directory ?? DefaultDirectory, FileName);

    /// <summary>读取已启用 provider；文件损坏时备份并回退空集合（受 S1 损坏闸门保护）。</summary>
    public static HashSet<string> Load(string? directory = null)
    {
        var list = LocalFileTransaction.ReadJsonOrBackup<HashSet<string>>(
            PathFor(directory), () => new HashSet<string>(), null, "backup");
        return Normalize(list);
    }

    /// <summary>保存启用集合；写入前过滤未知/未实现 id，返回 false 时原文件保持不变。</summary>
    public static bool TrySave(IEnumerable<string>? enabled, out string? error, string? directory = null)
    {
        var normalized = Normalize(enabled);
        try
        {
            LocalFileTransaction.MutateJsonStrict<HashSet<string>>(
                PathFor(directory),
                () => new HashSet<string>(),
                set =>
                {
                    set.Clear();
                    foreach (var id in normalized) set.Add(id);
                },
                null,
                "backup");
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Logging.Log.Warn($"备份启用配置保存失败，已保持原文件不变: {ex.Message}", "backup");
            return false;
        }
    }

    private static HashSet<string> Normalize(IEnumerable<string>? ids)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ids == null) return result;
        foreach (var id in ids)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (!ImplementedProviders.Contains(id, StringComparer.OrdinalIgnoreCase)) continue;
            result.Add(id.Trim().ToLowerInvariant());
        }
        return result;
    }
}
