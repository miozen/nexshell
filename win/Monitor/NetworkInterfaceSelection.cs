using System;
using System.Collections.Generic;
using System.Linq;

namespace NexShell.Monitor;

/// <summary>
/// 监控网卡选择的保留规则（S3/W4a）：切签清空基线/图表不能顺带清掉用户已选网卡；
/// 真正网卡消失时才回落到「自动」（由刷新时的可用性判定完成）。
/// </summary>
public static class NetworkInterfaceSelection
{
    public static string? KeepIfAvailable(string? selected, IEnumerable<string>? available)
    {
        if (string.IsNullOrWhiteSpace(selected) || selected == "自动") return null;
        return available != null && available.Contains(selected, StringComparer.Ordinal) ? selected : null;
    }

    /// <summary>刷新后选择是否失效：仅在之前有明确选择且新列表不再包含它时失效。</summary>
    public static bool IsSelectionLost(string? selected, IEnumerable<string>? refreshed) =>
        !string.IsNullOrWhiteSpace(selected)
        && selected != "自动"
        && KeepIfAvailable(selected, refreshed) == null;
}
