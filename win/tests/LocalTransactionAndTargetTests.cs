using System.Text.Json;
using NexShell.Sftp;
using NexShell.Store;
using Xunit;

namespace NexShell.Tests;

public sealed class LocalTransactionAndTargetTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nexshell-r1-3-" + Guid.NewGuid().ToString("N"));

    public LocalTransactionAndTargetTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    // ==================== WIN-BUG-011A ====================

    [Fact]
    public void QuickCommandStorePreservesIntentionalEmptyArrayAndBacksUpCorruptFile()
    {
        var path = Path.Combine(_dir, "quick-commands.json");
        File.WriteAllText(path, "[]");

        var emptyStore = new QuickCommandStore(_dir);
        Assert.Empty(emptyStore.Commands);
        Assert.Equal("[]", File.ReadAllText(path).Trim());

        var corruptDir = Path.Combine(_dir, "corrupt");
        Directory.CreateDirectory(corruptDir);
        var corruptPath = Path.Combine(corruptDir, "quick-commands.json");
        const string brokenContent = "{broken-json";
        File.WriteAllText(corruptPath, brokenContent);

        var recovered = new QuickCommandStore(corruptDir);
        Assert.NotEmpty(recovered.Commands);
        Assert.Equal(brokenContent, File.ReadAllText(corruptPath));
        Assert.NotEmpty(Directory.GetFiles(corruptDir, "quick-commands.json.corrupt.*"));
    }

    // ==================== WIN-BUG-011B ====================

    [Fact]
    public void MutateJsonStrictRefusesToOverwriteCorruptStoreAndCreatesBackup()
    {
        var credsPath = Path.Combine(_dir, "creds.dat");
        const string corruptPayload = "{ \"host-1\": invalid-json ";
        File.WriteAllText(credsPath, corruptPayload);

        Assert.Throws<InvalidDataException>(() =>
            LocalFileTransaction.MutateJsonStrict<Dictionary<string, string>>(
                credsPath,
                () => new Dictionary<string, string>(),
                map => map["host-2"] = "secret"));

        Assert.Equal(corruptPayload, File.ReadAllText(credsPath));
        Assert.NotEmpty(Directory.GetFiles(_dir, "creds.dat.corrupt.*"));
    }

    [Fact]
    public async Task MutateJsonStrictPreservesAllConcurrentReadModifyWriteUpdates()
    {
        var storePath = Path.Combine(_dir, "concurrent.json");
        const int workers = 8;
        const int perWorker = 10;

        var tasks = Enumerable.Range(0, workers).Select(w => Task.Run(() =>
        {
            for (var i = 0; i < perWorker; i++)
            {
                var key = $"w{w}-k{i}";
                LocalFileTransaction.MutateJsonStrict<Dictionary<string, string>>(
                    storePath,
                    () => new Dictionary<string, string>(),
                    map => map[key] = "ok");
            }
        })).ToArray();

        await Task.WhenAll(tasks);

        var finalMap = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(storePath))!;
        Assert.Equal(workers * perWorker, finalMap.Count);
    }

    // ==================== WIN-BUG-015B ====================

    [Fact]
    public void MoveEntryWithCrossVolumeFallbackCopiesNestedDirectoriesAndRemovesSource()
    {
        var srcDir = Path.Combine(_dir, "staging", "bundle");
        var subDir = Path.Combine(srcDir, "nested");
        Directory.CreateDirectory(subDir);
        File.WriteAllText(Path.Combine(srcDir, "root.txt"), "root-data");
        File.WriteAllText(Path.Combine(subDir, "leaf.bin"), "leaf-data");

        var dstDir = Path.Combine(_dir, "dest", "bundle");
        SftpTransfer.MoveEntryWithCrossVolumeFallback(srcDir, dstDir, forceCopyFallback: true);

        Assert.False(Directory.Exists(srcDir));
        Assert.Equal("root-data", File.ReadAllText(Path.Combine(dstDir, "root.txt")));
        Assert.Equal("leaf-data", File.ReadAllText(Path.Combine(dstDir, "nested", "leaf.bin")));
    }

    // ==================== WIN-BUG-019A ====================

    [Fact]
    public void CommandTargetResolverTracksStableSessionIdAndBlocksDisconnectedTarget()
    {
        var afterPredecessorClosed = new List<SessionTargetItem>
        {
            new("id-b", "Server B", Connected: true),
            new("id-c", "Server C", Connected: true),
        };

        var resolvedB = CommandTargetResolver.ResolveTargetSessionIds(
            SendTarget.Session("id-b", "Server B"),
            afterPredecessorClosed,
            activeSessionId: "id-c");
        Assert.Equal(new[] { "id-b" }, resolvedB);

        var whenBClosed = new List<SessionTargetItem>
        {
            new("id-c", "Server C", Connected: true),
        };
        var resolvedMissing = CommandTargetResolver.ResolveTargetSessionIds(
            SendTarget.Session("id-b", "Server B"),
            whenBClosed,
            activeSessionId: "id-c");
        Assert.Empty(resolvedMissing);

        var unavailable = CommandTargetResolver.ResolveTargetSessionIds(
            SendTarget.Unavailable("id-b", "Server B（已断开）"),
            whenBClosed,
            activeSessionId: "id-c");
        Assert.Empty(unavailable);
    }

    // ==================== S1: 损坏回退态禁止全量覆写 ====================

    [Fact]
    public void CorruptQuickCommandStoreRefusesFullSaveAndKeepsOriginalBytes()
    {
        var dir = Path.Combine(_dir, "corrupt-save");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "quick-commands.json");
        const string broken = "{broken-json";
        File.WriteAllText(path, broken);

        var store = new QuickCommandStore(dir);
        Assert.NotEmpty(store.Commands);           // 仅内存回退到默认集
        store.Save();                              // 必须被 EnsureWritable 拦下

        Assert.Equal(broken, File.ReadAllText(path));
        Assert.NotEmpty(Directory.GetFiles(dir, "quick-commands.json.corrupt.*"));
    }

    [Fact]
    public void CorruptMarkerIsClearedOnlyAfterStrictTransactionRebuild()
    {
        var path = Path.Combine(_dir, "state.json");
        File.WriteAllText(path, "{not-json");

        var state = LocalFileTransaction.ReadJsonOrBackup<List<string>>(path, () => new List<string>());
        Assert.Empty(state);
        Assert.True(LocalFileTransaction.IsMarkedCorrupt(path));
        Assert.Throws<InvalidDataException>(() => LocalFileTransaction.EnsureWritable(path));

        // 用户修复文件后，严格事务可重建并解除闸门；全量写入才恢复可用。
        File.WriteAllText(path, "[\"a\"]");
        LocalFileTransaction.MutateJsonStrict<List<string>>(path, () => new List<string>(), s => s.Add("b"));
        Assert.False(LocalFileTransaction.IsMarkedCorrupt(path));
        LocalFileTransaction.EnsureWritable(path);
        Assert.Equal("[\"a\",\"b\"]", File.ReadAllText(path));
    }
}
