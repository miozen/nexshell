using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace NexShell.UI;

/// <summary>
/// 远端 Linux 监控脚本构造与解析（无 WPF 依赖，供 MonitorSidebar 与单元测试共用）。
/// </summary>
public static class MonitorScript
{
    // Raw string literal (C# 11): shell/awk 引号原样书写，无需 verbatim 的双写转义。
    // 结束三引号必须顶格（列 0），否则其内容缩进会带入每条命令导致 dash 报错。
    private const string RawMonitorCommand = """
export LC_ALL=C
echo ===mon===
awk '{printf "uptime=%dd%dh%dm\n",$1/86400,($1%86400)/3600,($1%3600)/60}' /proc/uptime 2>/dev/null
echo "load=$(awk '{print $1","$2","$3}' /proc/loadavg 2>/dev/null)"
S1=$(awk '/^cpu /{t=0;for(x=2;x<=NF;x++)t+=$x; print $5, t}' /proc/stat 2>/dev/null)
P1=$(ps -eo pid=,etimes=,time=,rss=,comm= 2>/dev/null)
sleep 1
S2=$(awk '/^cpu /{t=0;for(x=2;x<=NF;x++)t+=$x; print $5, t}' /proc/stat 2>/dev/null)
P2=$(ps -eo pid=,etimes=,time=,rss=,comm= 2>/dev/null)
echo "$S1 $S2" | awk '{di=$3-$1; dt=$4-$2; if(dt>0) printf "cpu_busy=%.1f\n", 100-di*100/dt; else print "cpu_busy=0"}'
awk 'function fmt(v){if(v>=1024)return sprintf("%.1fG",v/1024); return sprintf("%.1fM",v)} /MemTotal:/{t=$2} /MemAvailable:/{a=$2} /MemFree:/{f=$2} /Buffers:/{b=$2} /Cached:/{c=$2} /SReclaimable:/{s=$2} END{if(t>0){if(a<=0)a=f+b+c+s; u=t-a; if(u<0)u=0; printf "mem=%.0f|%s/%s\n",u*100/t,fmt(u/1024),fmt(t/1024)}else print "mem=0|0.0M/0.0M"}' /proc/meminfo 2>/dev/null
free -m 2>/dev/null | awk 'function fmt(v){if(v>=1024)return sprintf("%.1fG",v/1024); return sprintf("%.1fM",v)} /^Swap:/{if($2>0)printf "swap=%.0f|%s/%s\n",$3*100/$2,fmt($3),fmt($2); else printf "swap=0|0.0M/0.0M\n"}'
printf "disks="; df -h 2>/dev/null | awk '$1 ~ /^\/dev/{printf "%s|%s|%s;",$6,$4,$2}'; echo
printf "procs="; { printf "%s\n" "$P1"; echo ===split===; printf "%s\n" "$P2"; } | awk 'function secs(v,  z,n){if(v ~ /-/){split(v,z,"-"); return z[1]*86400+secs(z[2])} n=split(v,z,":"); if(n==3)return z[1]*3600+z[2]*60+z[3]; if(n==2)return z[1]*60+z[2]; return v+0} $0=="===split==="{phase=1;next} !phase{a[$1]=$2","$3","$4","$5","$6","$7","$8","$9","$10","$11","$12;next} {split(a[$1],p,","); if(p[1]=="") next; cmd=$5; sub(/.*\//,"",cmd); et=$2-p[1]; cs=secs($3); ps=secs(p[2]); cpu=et>0?(cs-ps)*100/et:0; if(cpu<0)cpu=0; if(cpu>999)cpu=999; printf "%dM|%.0f%%|%s;",$4/1024,cpu,cmd}' | sort -t'|' -k2,2nr | head -5; echo
printf "netifs="; cat /proc/net/dev 2>/dev/null | tr ':' ' ' | awk 'NR>2 && $1!="lo"{printf "%s,",$1}'; echo
cat /proc/net/dev 2>/dev/null | tr ':' ' ' | awk 'NR>2 && $1!="lo" && $1 !~ /^(docker|veth|br-)/{print "netif="$1; print "netrx="$2; print "nettx="$10; print "netval="$2+$10; exit}'
""";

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
