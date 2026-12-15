using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace NexShell.UI;

/// <summary>
/// 远端 Linux 监控脚本构造与解析（无 WPF 依赖，供 MonitorSidebar 与单元测试共用）。
/// </summary>
public static class MonitorScript
{
    private const string RawMonitorCommand = @"export LC_ALL=C
echo ===mon===
awk '{printf ""uptime=%dd%dh%dm\n"",$1/86400,($1%86400)/3600,($1%3600)/60}' /proc/uptime 2>/dev/null
echo ""load=$(cut -d' ' -f1-3 /proc/loadavg 2>/dev/null | tr ' ' ',')""
awk '/^cpu /{i=$5;t=0;for(x=2;x<=NF;x++)t+=$x; printf ""cpu_idle=%d\ncpu_total=%d\n"",i,t; if(t>0)printf ""cpu=%.0f\n"",100-i*100/t; else print ""cpu=0""}' /proc/stat 2>/dev/null
free -m 2>/dev/null | awk '/^Mem:/{if($2>0)printf ""mem=%.0f|%.1fG/%.1fG\n"",$3*100/$2,$3/1024,$2/1024}'
free -m 2>/dev/null | awk '/^Swap:/{if($2>0)printf ""swap=%.0f|%.1fG/%.1fG\n"",$3*100/$2,$3/1024,$2/1024; else printf ""swap=0|0/0\n""}'
printf ""disks=""; df -h 2>/dev/null | awk '$1 ~ /^\/dev/{printf ""%s|%s|%s;"",$6,$4,$2}'; echo
printf ""procs=""; ps aux 2>/dev/null | sed 1d | sort -rk4 | awk 'NR<=5{c=$11; sub(/.*\//,"""",c); printf ""%dM|%s|%s;"",$6/1024,$3,c}'; echo
printf ""netifs=""; cat /proc/net/dev 2>/dev/null | tr ':' ' ' | awk 'NR>2 && $1!=""lo""{printf ""%s,"",$1}'; echo
cat /proc/net/dev 2>/dev/null | tr ':' ' ' | awk 'NR>2 && $1!=""lo"" && $1 !~ /^(docker|veth|br-)/{print ""netif=""$1; print ""netrx=""$2; print ""nettx=""$10; print ""netval=""$2+$10; exit}'
";

    /// <summary>强制 LF 行尾：Windows 源码 CRLF 经 SSH 发给 Debian dash (/bin/sh) 时，\r 会导致命令/重定向失败。</summary>
    public static string NormalizeLineEndings(string script) =>
        script.Replace("\r\n", "\n").Replace("\r", "\n");

    public static bool IsSafeInterfaceName(string name) =>
        !string.IsNullOrEmpty(name) && Regex.IsMatch(name, "^[A-Za-z0-9_.:@-]+$");

    /// <summary>默认采集自动选择的网卡；用户选择网卡时只覆写网络计数行，其他监控语义不变。</summary>
    public static string MonitorCommandFor(string? networkInterface)
    {
        var baseCmd = NormalizeLineEndings(RawMonitorCommand);
        if (string.IsNullOrWhiteSpace(networkInterface) || !IsSafeInterfaceName(networkInterface))
            return baseCmd;

        var extra = $@"cat /proc/net/dev 2>/dev/null | tr ':' ' ' | awk -v wanted='{networkInterface}' 'NR>2 && $1==wanted{{print ""netif=""$1; print ""netrx=""$2; print ""nettx=""$10; print ""netval=""$2+$10; exit}}'
";
        return baseCmd + NormalizeLineEndings(extra);
    }

    /// <summary>解析 ===mon=== 之后的 KEY=value 输出行（对齐 mac parseMonitor）。</summary>
    public static Dictionary<string, string> ParseMonitor(string output)
    {
        var m = new Dictionary<string, string>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var k = line[..eq].Trim();
            var v = line[(eq + 1)..].Trim();
            if (k.Length > 0) m[k] = v;
        }
        return m;
    }
}
