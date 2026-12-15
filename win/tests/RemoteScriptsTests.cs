using System;
using System.Diagnostics;
using NexShell.Monitor;
using Xunit;

namespace NexShell.Tests;

public class RemoteScriptsTests
{
    [Fact]
    public void SysInfoCommandFor_NormalizesPosixScriptAndSelectsWindowsWhenAppropriate()
    {
        var linuxCmd = RemoteScripts.SysInfoCommandFor(false, "debian");
        Assert.DoesNotContain("\r", linuxCmd, StringComparison.Ordinal);
        Assert.StartsWith("export LC_ALL=C\n", linuxCmd, StringComparison.Ordinal);

        Assert.Equal(RemoteScripts.SysInfoWindowsCommand, RemoteScripts.SysInfoCommandFor(true, "debian"));
        Assert.Equal(RemoteScripts.SysInfoWindowsCommand, RemoteScripts.SysInfoCommandFor(false, "windows"));
        Assert.Equal(RemoteScripts.SysInfoWindowsCommand, RemoteScripts.SysInfoCommandFor(false, "Windows_NT"));
    }

    [Fact]
    public void SysInfoCommandFor_ExecutesCleanlyOnPosixShell()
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
        psi.ArgumentList.Add(RemoteScripts.SysInfoCommandFor(false, "debian"));

        using var proc = Process.Start(psi);
        Assert.NotNull(proc);
        var stdout = proc!.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(10_000);

        Assert.Equal(0, proc.ExitCode);
        Assert.Equal("", stderr);
        Assert.Contains("hostname=", stdout, StringComparison.Ordinal);

        var info = SysInfoParser.Parse(stdout);
        Assert.False(string.IsNullOrWhiteSpace(info.Hostname));
    }

    [Theory]
    [InlineData("1.1.1.1")]
    [InlineData("example.com")]
    [InlineData("2001:db8::1")]
    [InlineData("node-01.internal")]
    public void TryBuildRouteCommand_AcceptsValidHostsAndQuotesSafely(string host)
    {
        var ok = RemoteScripts.TryBuildRouteCommand("  " + host + "  ", out var normalized, out var cmd, out var err);
        Assert.True(ok);
        Assert.Equal("", err);
        Assert.Equal(host, normalized);
        Assert.Contains("'" + host + "'", cmd, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-c 1 8.8.8.8")]
    [InlineData("-h")]
    [InlineData("1.1.1.1; rm -rf /")]
    [InlineData("$(whoami)")]
    [InlineData("host name")]
    public void TryBuildRouteCommand_RejectsInvalidOrInjectedHosts(string host)
    {
        var ok = RemoteScripts.TryBuildRouteCommand(host, out _, out var cmd, out var err);
        Assert.False(ok);
        Assert.Equal("", cmd);
        Assert.False(string.IsNullOrWhiteSpace(err));
    }
}
