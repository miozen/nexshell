using System;
using System.Collections.Generic;

namespace NexShell.Proxy;

/// <summary>
/// 旧 `proxies.json` 明文密码 → DPAPI 凭据库迁移（S1）：
/// 逐条独立判定，任一条失败只保留该条明文供下次重试，成功条目必须立即从磁盘脱敏，
/// 不允许「一条失败 → 整份文件保持明文」。
/// </summary>
public static class ProxyCredentialMigration
{
    /// <param name="proxies">(代理 id, 当前明文密码) 序列。</param>
    /// <param name="tryMigrate">把明文写入凭据库并校验；返回 false 视为失败。</param>
    /// <param name="onFailure">单条迁移失败回调（id, 原因），用于日志。</param>
    /// <returns>可以安全从配置文件中清除明文的代理 id 集合；空集合表示无需回写文件。</returns>
    public static IReadOnlySet<string> Migrate(
        IEnumerable<(string Id, string Password)> proxies,
        Func<string, string, bool> tryMigrate,
        Action<string, string>? onFailure = null)
    {
        var cleared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, password) in proxies)
        {
            if (string.IsNullOrEmpty(password)) continue;   // 本来就不含明文
            try
            {
                if (!tryMigrate(id, password))
                    throw new InvalidOperationException("凭据写入后校验失败");
            }
            catch (Exception ex)
            {
                onFailure?.Invoke(id, ex.Message);
                continue;
            }
            cleared.Add(id);
        }
        return cleared;
    }
}
