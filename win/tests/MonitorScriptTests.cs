using System;
using System.Diagnostics;
using NexShell.UI;
using Xunit;

namespace NexShell.Tests;

public class MonitorScriptTests
{
    [Fact]
    public void MonitorCommandFor_NormalizesLineEndingsAndSetsLocale()
    {
        var baseCmd = MonitorScript.MonitorCommandFor(null);
        Assert.DoesNotContain("\r", baseCmd, StringComparison.Ordinal);
        Assert.Contains("export LC_ALL=C\n", baseCmd, StringComparison.Ordinal);

        var ifaceCmd = MonitorScript.MonitorCommandFor("ens3");
        Assert.DoesNotContain("\r", ifaceCmd, StringComparison.Ordinal);
        Assert.Contains("wanted='ens3'", ifaceCmd, StringComparison.Ordinal);
    }

    [Fact]
    public void MonitorCommandFor_RejectsUnsafeInterfaceName()
    {
        var unsafeCmd = MonitorScript.MonitorCommandFor("eth0;rm -rf /");
        Assert.DoesNotContain("wanted=", unsafeCmd, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseMonitor_ParsesMetricsWithCrLfOrLf()
    {
        var sample = "===mon===\r\nuptime=3d4h5m\r\nload=0.12,0.10,0.09\r\ncpu_idle=900\ncpu_total=1000\nmem=45|1.8G/4.0G\n";
        var parsed = MonitorScript.ParseMonitor(sample);

        Assert.Equal("3d4h5m", parsed["uptime"]);
        Assert.Equal("0.12,0.10,0.09", parsed["load"]);
        Assert.Equal("900", parsed["cpu_idle"]);
        Assert.Equal("1000", parsed["cpu_total"]);
        Assert.Equal("45|1.8G/4.0G", parsed["mem"]);
    }

    [Fact]
    public void MonitorCommandFor_ExecutesCleanlyOnPosixShell()
    {
        if (!OperatingSystem.IsLinux()) return;

        var psi = new ProcessStartInfo
        {
            FileName = "/bin/sh",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(MonitorScript.MonitorCommandFor(null));

        using var proc = Process.Start(psi);
        Assert.NotNull(proc);
        var stdout = proc!.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(5000);

        Assert.Equal(0, proc.ExitCode);
        Assert.Equal("", stderr);
        Assert.Contains("===mon===", stdout, StringComparison.Ordinal);

        var parsed = MonitorScript.ParseMonitor(stdout);
        Assert.True(parsed.ContainsKey("uptime"));
        Assert.True(parsed.ContainsKey("cpu_idle"));
        Assert.True(parsed.ContainsKey("cpu_total"));
    }
}
