using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NexShell.Store;
using Xunit;

namespace NexShell.Tests;

/// <summary>S2：编辑主机漏回填 ConnectionType 的可测字段复制契约。</summary>
public sealed class S2UiClosureTests
{
    private sealed class Editable : IHostEditable
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string Host { get; set; } = "";
        public int Port { get; set; }
        public string Username { get; set; } = "";
        public string Group { get; set; } = "";
        public string OsId { get; set; } = "";
        public string KeyPath { get; set; } = "";
        public string ProxyId { get; set; } = "";
        public int ConnectionType { get; set; }
    }

    [Fact]
    public void EditCopiesEveryEditableFieldIncludingConnectionType()
    {
        var from = new Editable
        {
            Name = "web-01", Host = "10.0.0.9", Port = 2222, Username = "ops",
            Group = "生产", OsId = "linux", KeyPath = "%USERPROFILE%\\id_ed25519",
            ProxyId = "proxy-1", ConnectionType = 200
        };
        var target = new Editable { Id = "stable-id", Name = "old", ConnectionType = 100 };

        HostEntryFields.Apply(from, target);

        Assert.Equal("stable-id", target.Id);   // Id 不能被编辑覆盖，否则历史/凭据失联
        Assert.Equal("web-01", target.Name);
        Assert.Equal("10.0.0.9", target.Host);
        Assert.Equal(2222, target.Port);
        Assert.Equal("ops", target.Username);
        Assert.Equal("生产", target.Group);
        Assert.Equal("linux", target.OsId);
        Assert.Equal("%USERPROFILE%\\id_ed25519", target.KeyPath);
        Assert.Equal("proxy-1", target.ProxyId);
        Assert.Equal(200, target.ConnectionType);   // 原缺陷：编辑后类型改回 SSH
    }

    [Fact]
    public void BackupEnabledRoundTripsAndFiltersUnimplementedProviders()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nexshell-backup-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.True(BackupSettingsStore.TrySave(
                new[] { "webdav", "WEBDAV", "github", "google", "unknown", "local" }, out var error, dir));
            Assert.Null(error);

            var loaded = BackupSettingsStore.Load(dir);
            Assert.Equal(new[] { "local", "webdav" }, loaded.OrderBy(x => x).ToArray());
            Assert.DoesNotContain(loaded, x => x == "github" || x == "google" || x == "unknown");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void CorruptBackupSettingsDoNotEnableAnythingAndBlockOverwrite()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nexshell-backup-corrupt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "backup_settings.json");
            const string broken = "[\"webdav\"";
            File.WriteAllText(path, broken);

            Assert.Empty(BackupSettingsStore.Load(dir));
            Assert.True(LocalFileTransaction.IsMarkedCorrupt(path));
            Assert.False(BackupSettingsStore.TrySave(new[] { "webdav" }, out var error, dir));
            Assert.NotNull(error);
            Assert.Equal(broken, File.ReadAllText(path));   // S1 闸门：损坏态禁止全量覆写
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
