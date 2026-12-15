using System;
using System.Collections.Generic;
using System.IO;
using NexShell.Proxy;
using NexShell.Store;
using Xunit;

namespace NexShell.Tests;

/// <summary>S1：明文凭据迁移与损坏备份脱敏的定向测试。</summary>
public sealed class CredentialMigrationTests
{
    [Fact]
    public void PartialMigrationFailureStillClearsSuccessfulEntries()
    {
        var failures = new List<string>();
        var cleared = ProxyCredentialMigration.Migrate(
            new[] { ("p1", "secret-1"), ("p2", "secret-2"), ("p3", "") },
            (id, _) => id != "p2",
            (id, _) => failures.Add(id));

        Assert.Equal(new[] { "p1" }, cleared);
        Assert.Equal(new[] { "p2" }, failures);
        // p2 的明文应保留在磁盘，p1 可从磁盘抹掉，p3 本就无明文。
        Assert.False(cleared.Contains("p2"));
        Assert.False(cleared.Contains("p3"));
    }

    [Fact]
    public void MigrationThrowsOnlySuppressesThatEntry()
    {
        var cleared = ProxyCredentialMigration.Migrate(
            new[] { ("a", "pw-a"), ("b", "pw-b"), ("c", "pw-c") },
            (id, _) => id == "b" ? throw new InvalidOperationException("DPAPI 不可用") : true);

        Assert.Equal(new[] { "a", "c" }, cleared);
    }

    [Fact]
    public void NoLegacyPasswordMeansNoRewrite()
    {
        var called = false;
        var cleared = ProxyCredentialMigration.Migrate(
            new[] { ("a", ""), ("b", "") },
            (_, _) => { called = true; return true; });

        Assert.Empty(cleared);
        Assert.False(called);
    }

    [Fact]
    public void RedactionRemovesPlainPasswordsFromCorruptBackup()
    {
        const string json = "{\"url\":\"https://dav.example/x\",\"username\":\"u\",\"password\":\"s3cr3t\",\"Password\":\"pa\\\"ss\"}";
        var redacted = ConfigCredentialRedaction.RedactPasswords(json);

        Assert.DoesNotContain("s3cr3t", redacted);
        Assert.DoesNotContain("pa\\\"ss", redacted);
        Assert.Contains("\"url\":\"https://dav.example/x\"", redacted);
        Assert.Contains("\"username\":\"u\"", redacted);
    }

    [Fact]
    public void CorruptBackupUsesSanitizedContent()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nexshell-redact-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "webdav.json");
            const string plaintext = "proxy-secret-42";
            File.WriteAllText(path, "{broken \"password\":\"" + plaintext + "\"}");

            var backup = NexShell.Store.LocalFileTransaction.BackupCorruptFile(
                path, "解析失败", "backup", ConfigCredentialRedaction.RedactPasswords);

            Assert.NotNull(backup);
            Assert.DoesNotContain(plaintext, File.ReadAllText(backup!));
            Assert.Equal("{broken \"password\":\"" + plaintext + "\"}", File.ReadAllText(path)); // 原文件不动
            Assert.True(NexShell.Store.LocalFileTransaction.IsMarkedCorrupt(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
