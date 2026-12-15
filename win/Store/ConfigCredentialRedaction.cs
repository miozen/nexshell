using System.Text.RegularExpressions;

namespace NexShell.Store;

/// <summary>
/// 生成损坏配置备份前的脱敏：旧版 `proxies.json` / `webdav.json` 可能仍带明文 password，
/// 直接 File.Copy 到 `.corrupt.*` 会把明文凭据再复制一份到磁盘。
/// 这里按字段名清空字符串值（大小写不敏感、兼容转义引号），只用于备份副本，不改动原文件。
/// </summary>
public static class ConfigCredentialRedaction
{
    private static readonly Regex PasswordField = new(
        "(\"password\"\\s*:\\s*)\"(?:\\\\.|[^\"\\\\])*\"",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string RedactPasswords(string text) =>
        string.IsNullOrEmpty(text) ? text : PasswordField.Replace(text, "$1\"\"");
}
