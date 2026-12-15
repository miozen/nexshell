using System;

namespace NexShell.Terminal;

/// <summary>
/// D-005 兼容优先回退的判定逻辑（纯函数，便于单元测试）：
/// 私钥格式不受支持可在建连前判定；算法不兼容只能在握手失败后依据错误文本判定。
/// 两类回退都要求配置了私钥、无代理，并且系统 OpenSSH 可用（代理路径仍按 WIN-BUG-013A 拒绝静默直连）。
/// </summary>
public static class OpenSshFallbackPolicy
{
    /// <summary>私钥加载失败（格式/加密方式不受 SSH.NET 支持）→ 交给系统 OpenSSH 的 -i 处理。</summary>
    public static bool IsPrivateKeyUnsupported(Exception? keyLoadError) => keyLoadError != null;

    /// <summary>算法协商失败：SSH.NET 与 OpenSSH 的错误文案都覆盖，避免只认英文一种实现。</summary>
    public static bool IsAlgorithmMismatch(Exception? error)
    {
        for (var e = error; e != null; e = e.InnerException)
        {
            var m = e.Message ?? "";
            if (m.Contains("no matching", StringComparison.OrdinalIgnoreCase)
                || m.Contains("algorithm negotiation", StringComparison.OrdinalIgnoreCase)
                || m.Contains("algorithm mismatch", StringComparison.OrdinalIgnoreCase)
                || (m.Contains("algorithm", StringComparison.OrdinalIgnoreCase)
                    && (m.Contains("not supported", StringComparison.OrdinalIgnoreCase)
                        || m.Contains("unsupported", StringComparison.OrdinalIgnoreCase)))
                || m.Contains("算法协商", StringComparison.Ordinal)
                || m.Contains("不支持的算法", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    /// <summary>握手失败后能否改用系统 OpenSSH 重试：必须有私钥且无代理（密码无法非交互地交给 ssh.exe）。</summary>
    public static bool CanRetryWithOpenSsh(Exception? error, string? keyPath, bool proxyConfigured) =>
        !proxyConfigured
        && !string.IsNullOrWhiteSpace(keyPath)
        && IsAlgorithmMismatch(error);
}
