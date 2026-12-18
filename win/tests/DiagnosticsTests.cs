using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexShell.Diagnostics;
using NexShell.Terminal;
using Xunit;

namespace NexShell.Tests;

public sealed class DiagnosticsTests
{
    [Fact]
    public void RingBufferKeepsFixedCapacityInChronologicalOrder()
    {
        var ring = new DiagnosticRingBuffer(8);
        for (var i = 1; i <= 12; i++)
            ring.Add(new DiagnosticEvent(i, i, "test", "session", 0, 0, 0, DiagnosticBackend.Unknown, ""));

        Assert.Equal(8, ring.Capacity);
        Assert.Equal(8, ring.Count);
        var snapshot = ring.Snapshot();
        Assert.Equal(8, snapshot.Length);
        Assert.Equal(5, snapshot[0].Sequence);
        Assert.Equal(12, snapshot[^1].Sequence);
    }

    [Fact]
    public void CountersAreThreadSafeAndPeakNeverMovesBackwards()
    {
        var diagnostics = new SessionDiagnostics("counter-test");
        Parallel.For(0, 8, _ =>
        {
            for (var i = 0; i < 500; i++)
                diagnostics.Increment(DiagnosticCounter.InputEvents);
        });

        Assert.Equal(4000, diagnostics.Get(DiagnosticCounter.InputEvents));
        diagnostics.ObserveMax(DiagnosticCounter.OutputPendingMessages, 12);
        diagnostics.ObserveMax(DiagnosticCounter.OutputPendingMessages, 5);
        Assert.Equal(12, diagnostics.Get(DiagnosticCounter.OutputPendingMessages));
    }

    [Fact]
    public void SnapshotCarriesCorrelationIdsAndDetailedEventsAreOffByDefault()
    {
        var diagnostics = new SessionDiagnostics("session-1", 16);
        Assert.False(diagnostics.DetailedEventsEnabled);
        diagnostics.RecordDetailed("should-not-appear");
        Assert.Empty(diagnostics.CreateSnapshot(false).RecentEvents);

        diagnostics.SetBackend(DiagnosticBackend.SshNet);
        diagnostics.SetConnectionAttempt(7);
        diagnostics.AdvanceSessionEpoch();
        diagnostics.AdvancePageEpoch();
        diagnostics.Record("connection", "user@example.test 192.0.2.10 C:\\tmp\\secret \"value\"");

        var snapshot = diagnostics.CreateSnapshot(true);
        Assert.Equal("session-1", snapshot.SessionId);
        Assert.Equal(7, snapshot.ConnectionAttemptId);
        Assert.Equal(1, snapshot.SessionEpoch);
        Assert.Equal(1, snapshot.PageEpoch);
        Assert.Equal("SshNet", snapshot.Backend);
        Assert.True(snapshot.Connected);
        Assert.DoesNotContain("user@example.test", snapshot.RecentEvents.Select(e => e.Detail));
        Assert.DoesNotContain("192.0.2.10", snapshot.RecentEvents.Select(e => e.Detail));
    }

    [Fact]
    public void DiagnosticTextRedactsSensitiveShapesAndExceptionSummaryKeepsType()
    {
        var sanitized = DiagnosticText.Sanitize(
            "user@example.com 192.168.1.8 C:\\home\\secret \"quoted value\" abcdefghijklmnopqrstuvwxyz");

        Assert.DoesNotContain("user@example.com", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("192.168.1.8", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("abcdefghijklmnopqrstuvwxyz", sanitized, StringComparison.Ordinal);
        Assert.Contains("<principal>", sanitized, StringComparison.Ordinal);
        Assert.Contains("<ip>", sanitized, StringComparison.Ordinal);

        var summary = DiagnosticText.ExceptionSummary(new InvalidOperationException("boom \"secret\""));
        Assert.StartsWith("InvalidOperationException:", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void MonotonicClockReportsElapsedMilliseconds()
    {
        var start = DiagnosticClock.Now();
        Thread.Sleep(5);
        var end = DiagnosticClock.Now();

        Assert.True(DiagnosticClock.ElapsedMilliseconds(start, end) >= 1.0);
        Assert.Equal(0.0, DiagnosticClock.ElapsedMilliseconds(end, end));
    }

    [Fact]
    public void SerialWriterRecordsInputEnqueueAndCompletedWrites()
    {
        using var gate = new ManualResetEventSlim(false);
        using var completed = new ManualResetEventSlim(false);
        var writeCount = 0;
        var diagnostics = new SessionDiagnostics("writer-test");

        using var writer = new TerminalSerialWriter(
            _ =>
            {
                gate.Wait(2000);
                if (Interlocked.Increment(ref writeCount) == 3) completed.Set();
            },
            (_, _) => { },
            diagnostics: diagnostics);

        Assert.True(writer.EnqueueInput(new byte[] { 1 }));
        Assert.True(writer.EnqueueInput(new byte[] { 2 }));
        Assert.True(writer.EnqueueInput(new byte[] { 3 }));

        Assert.Equal(3, diagnostics.Get(DiagnosticCounter.InputEnqueued));
        Assert.Equal(3, diagnostics.Get(DiagnosticCounter.InputBytes));
        Assert.True(writer.PeakQueueDepth >= 1);

        gate.Set();
        Assert.True(completed.Wait(2000));
        Assert.True(SpinWait.SpinUntil(() => diagnostics.Get(DiagnosticCounter.WriteCompleted) == 3, 1000));
        Assert.Equal(3, diagnostics.Get(DiagnosticCounter.WriteCompleted));
        Assert.Equal(0, diagnostics.Get(DiagnosticCounter.WriteFailed));
    }

    [Fact]
    public void OutputBatcherRecordsDroppedBytesAndPeakQueue()
    {
        var diagnostics = new SessionDiagnostics("batcher-test");
        using var batcher = new TerminalOutputBatcher(
            () => { },
            flushDelayMs: 10_000,
            maxBatchBytes: 1024,
            maxPendingBytes: 2500,
            diagnostics: diagnostics);

        for (var i = 0; i < 5; i++)
            batcher.Enqueue(new byte[800]);

        Assert.Equal(5, diagnostics.Get(DiagnosticCounter.OutputEnqueued));
        Assert.True(diagnostics.Get(DiagnosticCounter.OutputDroppedChunks) >= 2);
        Assert.True(diagnostics.Get(DiagnosticCounter.OutputDroppedBytes) >= 1600);
        Assert.True(batcher.PeakQueuedBytes <= 2500);
        Assert.True(batcher.PeakQueuedBytes > 0);
    }

    [Fact]
    public void ConnectionLifecycleEpochIsReadOnlyAndStaleAttemptsAreObservable()
    {
        var lifecycle = new ConnectionLifecycle();
        var attempt = lifecycle.Begin();

        Assert.Equal(1, attempt.Epoch);
        Assert.Equal(1, lifecycle.Epoch);

        lifecycle.Invalidate();
        Assert.Equal(2, lifecycle.Epoch);
        Assert.Throws<ConnectionSupersededException>(() => lifecycle.ThrowIfStale(attempt.Epoch));
    }

    [Fact]
    public void SnapshotWriterWritesJsonAndKeepsAtMostFiveFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nexshell-diag-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            for (var i = 0; i < 6; i++)
            {
                var path = DiagnosticSnapshotWriter.Write(new DiagnosticSnapshot { AppVersion = "test" }, dir);
                Assert.False(string.IsNullOrEmpty(path));
                Thread.Sleep(5);
            }

            var files = Directory.GetFiles(dir, "nexshell-diagnostic-*.json");
            Assert.Equal(5, files.Length);
            var json = File.ReadAllText(files[0]);
            Assert.Contains("nexshell-diagnostic-snapshot", json, StringComparison.Ordinal);
            Assert.Contains("test", json, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
