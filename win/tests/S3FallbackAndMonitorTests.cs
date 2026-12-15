using System;
using System.Collections.Generic;
using NexShell.Monitor;
using NexShell.Terminal;
using Xunit;

namespace NexShell.Tests;

/// <summary>S3：D-005 系统 OpenSSH 回退判定的定向测试。</summary>
public sealed class S3FallbackAndMonitorTests
{
    [Fact]
    public void UnsupportedPrivateKeyTriggersFallback()
    {
        Assert.True(OpenSshFallbackPolicy.IsPrivateKeyUnsupported(new InvalidDataException("unsupported key format")));
        Assert.False(OpenSshFallbackPolicy.IsPrivateKeyUnsupported(null));
    }

    [Theory]
    [InlineData("No matching host key type found. Their offer: ssh-rsa")]
    [InlineData("Algorithm negotiation fail")]
    [InlineData("算法协商失败：不支持的算法")]
    [InlineData("inner")]
    public void AlgorithmMismatchRecognizesBothImplementations(string message)
    {
        var error = message == "inner"
            ? new Exception("握手失败", new Exception("no matching cipher found"))
            : new Exception(message);
        Assert.True(OpenSshFallbackPolicy.IsAlgorithmMismatch(error));
    }

    [Fact]
    public void AlgorithmMismatchIgnoresAuthAndNetworkFailures()
    {
        Assert.False(OpenSshFallbackPolicy.IsAlgorithmMismatch(new Exception("Permission denied (publickey).")));
        Assert.False(OpenSshFallbackPolicy.IsAlgorithmMismatch(new Exception("Connection refused")));
        Assert.False(OpenSshFallbackPolicy.IsAlgorithmMismatch(null));
    }

    [Fact]
    public void RetryRequiresKeyAndNoProxy()
    {
        var mismatch = new Exception("no matching host key type found");
        Assert.True(OpenSshFallbackPolicy.CanRetryWithOpenSsh(mismatch, "C:\\keys\\id_ed25519", false));
        Assert.False(OpenSshFallbackPolicy.CanRetryWithOpenSsh(mismatch, "", false));
        Assert.False(OpenSshFallbackPolicy.CanRetryWithOpenSsh(mismatch, "key", true));
        Assert.False(OpenSshFallbackPolicy.CanRetryWithOpenSsh(new Exception("Permission denied"), "key", false));
    }

    [Fact]
    public void TabSwitchPreservesSelectedInterfaceWhenStillAvailable()
    {
        var available = new List<string> { "eth0", "wlan0" };
        Assert.Equal("wlan0", NetworkInterfaceSelection.KeepIfAvailable("wlan0", available));
        Assert.False(NetworkInterfaceSelection.IsSelectionLost("wlan0", available));
        Assert.True(NetworkInterfaceSelection.IsSelectionLost("eth9", available));
        Assert.False(NetworkInterfaceSelection.IsSelectionLost(null, available));
        Assert.False(NetworkInterfaceSelection.IsSelectionLost("自动", available));
        Assert.Null(NetworkInterfaceSelection.KeepIfAvailable("wlan0", new[] { "eth0" }));
    }
}
