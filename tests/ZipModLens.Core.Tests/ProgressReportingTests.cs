using System.Collections.Concurrent;
using System.Diagnostics;
using ZipModLens.Core.Domain;
using ZipModLens.Core.Scanning;
using ZipModLens.Core.Tests.Fixtures;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class ProgressReportingTests : IDisposable
{
    private readonly string _tempRoot;

    public ProgressReportingTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ZipModLens_FIX05_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "mods"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "UserData", "chara"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ParallelProgress_DoesNotRegressWithinStage()
    {
        var modsDir = Path.Combine(_tempRoot, "mods");
        for (var i = 0; i < 60; i++)
        {
            var zip = SyntheticZipmodBuilder.BuildZip(
                ("manifest.xml", $"<manifest schema-ver=\"1\"><guid>com.prog.mod{i:D3}</guid></manifest>"));
            File.WriteAllBytes(Path.Combine(modsDir, $"m_{i:D3}.zipmod"), zip);
        }

        var events = new ConcurrentQueue<(int Processed, int Total)>();
        var progress = new DirectProgress<(int Processed, int Total)>(p => events.Enqueue(p));

        ModScanner.ScanDirectory(modsDir, progress: progress);

        var list = events.ToArray();
        Assert.NotEmpty(list);
        for (var i = 1; i < list.Length; i++)
        {
            Assert.True(list[i].Processed >= list[i - 1].Processed,
                $"Progress regressed at index {i}: {list[i - 1].Processed} -> {list[i].Processed}");
            Assert.Equal(60, list[i].Total);
        }

        Assert.Equal(60, list[^1].Processed);
        Assert.Equal(60, list[^1].Total);
    }

    [Fact]
    public async Task CombinedProgress_RemainsConsistent()
    {
        var modsDir = Path.Combine(_tempRoot, "mods");
        var charaDir = Path.Combine(_tempRoot, "UserData", "chara");

        for (var i = 0; i < 30; i++)
        {
            var zip = SyntheticZipmodBuilder.BuildZip(
                ("manifest.xml", $"<manifest schema-ver=\"1\"><guid>com.comb.mod{i:D3}</guid></manifest>"));
            File.WriteAllBytes(Path.Combine(modsDir, $"m_{i:D3}.zipmod"), zip);
        }

        var card = SyntheticCardBuilder.BuildHs2Card([("Parameter2", "0.0.0", [1])]);
        for (var i = 0; i < 20; i++)
        {
            File.WriteAllBytes(Path.Combine(charaDir, $"c_{i:D3}.png"), card);
        }

        var events = new ConcurrentQueue<ScanProgress>();
        var progress = new DirectProgress<ScanProgress>(p => events.Enqueue(p));

        var snapshot = await ScanCoordinator.RunAsync(ScanCoordinator.CreateScopeFromGameRoot(_tempRoot), progress: progress);

        var scanEvents = events
            .Where(static p => p.Phase.StartsWith("Scanning", StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(scanEvents);
        var lastDone = -1;
        var lastPct = -1.0;
        foreach (var e in scanEvents)
        {
            Assert.Equal(snapshot.ScanId, e.ScanId);
            Assert.True(e.Processed >= lastDone, $"Combined processed regressed: {lastDone} -> {e.Processed}");
            lastDone = e.Processed;

            if (e.Total > 0)
            {
                var pct = (double)e.Processed / e.Total;
                Assert.True(pct >= lastPct, $"Progress percentage regressed: {lastPct:P2} -> {pct:P2}");
                lastPct = pct;
            }
        }

        Assert.Equal(50, scanEvents[^1].Processed);
        Assert.Equal(50, scanEvents[^1].Total);
    }

    [Fact]
    public async Task CompletedScan_ReportsFinalProgress()
    {
        var modsDir = Path.Combine(_tempRoot, "mods");
        var charaDir = Path.Combine(_tempRoot, "UserData", "chara");

        File.WriteAllBytes(
            Path.Combine(modsDir, "m.zipmod"),
            SyntheticZipmodBuilder.BuildZip(("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.final.mod</guid></manifest>")));
        File.WriteAllBytes(
            Path.Combine(charaDir, "c.png"),
            SyntheticCardBuilder.BuildHs2Card([("Parameter2", "0.0.0", [1])]));

        var events = new ConcurrentQueue<ScanProgress>();
        var progress = new DirectProgress<ScanProgress>(p => events.Enqueue(p));

        await ScanCoordinator.RunAsync(ScanCoordinator.CreateScopeFromGameRoot(_tempRoot), progress: progress);

        var all = events.ToArray();
        Assert.NotEmpty(all);
        Assert.Contains(all, static p => p.Phase.StartsWith("Scanning", StringComparison.Ordinal) && p.Processed == 2 && p.Total == 2);
        Assert.Equal("Resolving dependencies", all[^1].Phase);
        Assert.Equal(1, all[^1].Processed);
        Assert.Equal(1, all[^1].Total);
    }

    [Fact]
    public async Task CancelledScan_DoesNotPublishLateProgress()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new ConcurrentQueue<ScanProgress>();

        using var controller = new ScanSessionController(async (_, _, progress, ct) =>
        {
            progress?.Report(new ScanProgress(Guid.NewGuid(), "BEFORE_CANCEL", 1, 10));
            started.TrySetResult();
            using var reg = ct.Register(() => cancelled.TrySetResult());
            await cancelled.Task;
            progress?.Report(new ScanProgress(Guid.NewGuid(), "AFTER_CANCEL", 2, 10));
            ct.ThrowIfCancellationRequested();
            throw new UnreachableException();
        });

        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        var scanTask = controller.StartScanAsync(scope, new DirectProgress<ScanProgress>(p => events.Enqueue(p)));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await controller.CancelAsync();
        await scanTask;

        Assert.Contains(events, static e => e.Phase == "BEFORE_CANCEL");
        Assert.DoesNotContain(events, static e => e.Phase == "AFTER_CANCEL");
    }

    [Fact]
    public async Task RestartedScan_RejectsPreviousProgress()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var events = new ConcurrentQueue<ScanProgress>();
        var call = 0;

        using var controller = new ScanSessionController(async (_, _, progress, ct) =>
        {
            var idx = Interlocked.Increment(ref call);
            if (idx == 1)
            {
                firstStarted.TrySetResult();
                using var reg = ct.Register(() => releaseFirst.TrySetResult());
                await releaseFirst.Task;
                progress?.Report(new ScanProgress(Guid.NewGuid(), "OLD_SCAN", 5, 10));
                ct.ThrowIfCancellationRequested();
            }

            var id = Guid.NewGuid();
            progress?.Report(new ScanProgress(id, "NEW_SCAN", 1, 1));
            return new ScanSnapshot(
                id,
                DateTimeOffset.UtcNow,
                ScanCoordinator.CreateScopeFromGameRoot(_tempRoot),
                ScanCompletionState.Completed,
                new FileCounts(0, 0, 0, 0),
                new FileCounts(0, 0, 0, 0),
                [],
                [],
                [],
                [],
                []);
        });

        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        var sink = new DirectProgress<ScanProgress>(p => events.Enqueue(p));
        var first = controller.StartScanAsync(scope, sink);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var second = await controller.StartScanAsync(scope, sink);
        await first;

        Assert.Equal(ScanCompletionState.Completed, second.State);
        Assert.DoesNotContain(events, static e => e.Phase == "OLD_SCAN");
        Assert.Contains(events, static e => e.Phase == "NEW_SCAN");
    }

    [Fact]
    public async Task EmptyDirectory_ReportsConsistentProgress()
    {
        var events = new ConcurrentQueue<ScanProgress>();
        var progress = new DirectProgress<ScanProgress>(p => events.Enqueue(p));

        var snapshot = await ScanCoordinator.RunAsync(ScanCoordinator.CreateScopeFromGameRoot(_tempRoot), progress: progress);

        Assert.Equal(ScanCompletionState.Completed, snapshot.CompletionState);
        var all = events.ToArray();
        Assert.NotEmpty(all);
        Assert.All(all, static e =>
        {
            Assert.True(e.Processed >= 0);
            Assert.True(e.Total >= 0);
            Assert.True(e.Processed <= e.Total);
        });
        Assert.Contains(all, static e => e.Phase.StartsWith("Scanning", StringComparison.Ordinal) && e.Processed == 0 && e.Total == 0);
        Assert.Equal("Resolving dependencies", all[^1].Phase);
    }

    private sealed class DirectProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
