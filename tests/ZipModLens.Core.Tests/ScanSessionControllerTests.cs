using System.Collections.Concurrent;
using System.Text.Json;
using ZipModLens.Core.Domain;
using ZipModLens.Core.Export;
using ZipModLens.Core.Scanning;
using ZipModLens.Core.Tests.Fixtures;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class ScanSessionControllerTests : IDisposable
{
    private readonly string _tempRoot;

    public ScanSessionControllerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ZipModLens_T19_" + Guid.NewGuid().ToString("N"));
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
    public async Task StartScanAsync_ReportsProgressAndStoresCompletedSnapshot()
    {
        var mod = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.test.mod</guid></manifest>"));
        File.WriteAllBytes(Path.Combine(_tempRoot, "mods", "test.zipmod"), mod);

        using var controller = new ScanSessionController();
        var progressEvents = new ConcurrentQueue<ScanProgress>();
        var progress = new SyncProgress<ScanProgress>(p => progressEvents.Enqueue(p));

        var outcome = await controller.StartScanAsync(ScanCoordinator.CreateScopeFromGameRoot(_tempRoot), progress);

        Assert.Equal(ScanCompletionState.Completed, outcome.State);
        Assert.NotNull(outcome.Snapshot);
        Assert.Same(outcome.Snapshot, controller.DisplayedSnapshot);
        Assert.Same(outcome.Snapshot, controller.CurrentSnapshot);
        Assert.Same(outcome.Snapshot, controller.PreviousCompletedSnapshot);
        Assert.False(controller.IsScanning);
        Assert.NotEmpty(progressEvents);
    }

    [Fact]
    public async Task CancelAsync_PreservesPreviousCompletedSnapshotAndMarksCancelled()
    {
        var firstCompleted = MakeDummySnapshot(ScanCompletionState.Completed);
        var startedSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;

        using var controller = new ScanSessionController(async (_, _, _, ct) =>
        {
            if (Interlocked.Increment(ref callCount) == 1)
            {
                return firstCompleted;
            }

            startedSecond.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return MakeDummySnapshot(ScanCompletionState.Completed);
        });

        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        var firstOutcome = await controller.StartScanAsync(scope);
        Assert.Equal(ScanCompletionState.Completed, firstOutcome.State);

        var secondTask = controller.StartScanAsync(scope);
        await startedSecond.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await controller.CancelAsync();
        var secondOutcome = await secondTask;

        Assert.Equal(ScanCompletionState.Cancelled, secondOutcome.State);
        Assert.Equal(ScanCompletionState.Cancelled, controller.LastCompletionState);
        Assert.Same(firstCompleted, controller.PreviousCompletedSnapshot);
        Assert.False(controller.IsScanning);
    }

    [Fact]
    public async Task ImmediateRestart_CancelsFirstScanAndDiscardsStaleResult()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondSnapshot = MakeDummySnapshot(ScanCompletionState.Completed);
        var callCount = 0;

        using var controller = new ScanSessionController(async (_, _, _, ct) =>
        {
            var index = Interlocked.Increment(ref callCount);
            if (index == 1)
            {
                firstStarted.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return MakeDummySnapshot(ScanCompletionState.Partial);
            }

            return secondSnapshot;
        });

        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        var firstTask = controller.StartScanAsync(scope);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Immediately start a second scan without manual cancel
        var secondOutcome = await controller.StartScanAsync(scope);
        var firstOutcome = await firstTask;

        Assert.Equal(ScanCompletionState.Cancelled, firstOutcome.State);
        Assert.Equal(ScanCompletionState.Completed, secondOutcome.State);
        Assert.Same(secondSnapshot, controller.DisplayedSnapshot);
        Assert.Same(secondSnapshot, controller.CurrentSnapshot);
        Assert.Same(secondSnapshot, controller.PreviousCompletedSnapshot);
        Assert.False(controller.IsScanning);
    }

    [Fact]
    public async Task CompletedThenCancelled_RestoresCompletedSnapshot()
    {
        var completedA = MakeDummySnapshot(ScanCompletionState.Completed);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = 0;

        using var controller = new ScanSessionController(async (_, _, _, ct) =>
        {
            if (Interlocked.Increment(ref call) == 1)
            {
                return completedA;
            }

            secondStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return MakeDummySnapshot(ScanCompletionState.Completed);
        });

        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        await controller.StartScanAsync(scope);

        var scanB = controller.StartScanAsync(scope);
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await controller.CancelAsync();
        var outcomeB = await scanB;

        Assert.Equal(ScanCompletionState.Cancelled, outcomeB.State);
        Assert.Same(completedA, controller.DisplayedSnapshot);
        Assert.Same(completedA, outcomeB.DisplayedSnapshot);
        Assert.Equal(ScanCompletionState.Completed, controller.DisplayedSnapshot!.CompletionState);
    }

    [Fact]
    public async Task CompletedPartialCancelled_RestoresLastCompletedSnapshot()
    {
        var completedA = MakeDummySnapshot(ScanCompletionState.Completed);
        var partialB = MakeDummySnapshot(ScanCompletionState.Partial);
        var thirdStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = 0;

        using var controller = new ScanSessionController(async (_, _, _, ct) =>
        {
            return Interlocked.Increment(ref call) switch
            {
                1 => completedA,
                2 => partialB,
                _ => await WaitUntilCancelledAsync(thirdStarted, ct)
            };
        });

        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        await controller.StartScanAsync(scope);
        Assert.Same(completedA, controller.DisplayedSnapshot);

        await controller.StartScanAsync(scope);
        Assert.Same(partialB, controller.DisplayedSnapshot);
        Assert.Same(completedA, controller.PreviousCompletedSnapshot);

        var scanC = controller.StartScanAsync(scope);
        await thirdStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await controller.CancelAsync();
        var outcomeC = await scanC;

        Assert.Equal(ScanCompletionState.Cancelled, outcomeC.State);
        Assert.Same(completedA, controller.DisplayedSnapshot);
        Assert.Same(completedA, controller.CurrentSnapshot);
        Assert.Same(completedA, outcomeC.DisplayedSnapshot);
        Assert.Equal(ScanCompletionState.Completed, controller.DisplayedSnapshot!.CompletionState);
    }

    [Fact]
    public async Task PartialThenCancelled_PreservesExplicitPartialResult()
    {
        var partialA = MakeDummySnapshot(ScanCompletionState.Partial);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = 0;

        using var controller = new ScanSessionController(async (_, _, _, ct) =>
        {
            if (Interlocked.Increment(ref call) == 1)
            {
                return partialA;
            }

            return await WaitUntilCancelledAsync(secondStarted, ct);
        });

        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        await controller.StartScanAsync(scope);
        Assert.Same(partialA, controller.DisplayedSnapshot);
        Assert.Null(controller.PreviousCompletedSnapshot);

        var scanB = controller.StartScanAsync(scope);
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await controller.CancelAsync();
        var outcomeB = await scanB;

        Assert.Equal(ScanCompletionState.Cancelled, outcomeB.State);
        Assert.Same(partialA, controller.DisplayedSnapshot);
        Assert.Same(partialA, outcomeB.DisplayedSnapshot);
        Assert.Equal(ScanCompletionState.Partial, controller.DisplayedSnapshot!.CompletionState);
    }

    [Fact]
    public async Task CancelledWithoutPreviousSnapshot_DisplaysNoResult()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var controller = new ScanSessionController((_, _, _, ct) => WaitUntilCancelledAsync(started, ct));

        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        var scanTask = controller.StartScanAsync(scope);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await controller.CancelAsync();
        var outcome = await scanTask;

        Assert.Equal(ScanCompletionState.Cancelled, outcome.State);
        Assert.Null(controller.DisplayedSnapshot);
        Assert.Null(outcome.DisplayedSnapshot);
        Assert.Null(controller.PreviousCompletedSnapshot);
    }

    [Fact]
    public async Task FailedScan_DoesNotDiscardPreviousValidSnapshot()
    {
        var completedA = MakeDummySnapshot(ScanCompletionState.Completed);
        var call = 0;

        using var controller = new ScanSessionController((_, _, _, _) =>
        {
            if (Interlocked.Increment(ref call) == 1)
            {
                return Task.FromResult(completedA);
            }

            return Task.FromException<ScanSnapshot>(new InvalidOperationException("Simulated unexpected failure"));
        });

        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        await controller.StartScanAsync(scope);

        var failedOutcome = await controller.StartScanAsync(scope);

        Assert.NotNull(failedOutcome.ErrorMessage);
        Assert.Same(completedA, controller.DisplayedSnapshot);
        Assert.Same(completedA, failedOutcome.DisplayedSnapshot);
        Assert.Equal(ScanCompletionState.Completed, controller.DisplayedSnapshot!.CompletionState);
    }

    [Fact]
    public async Task DisplayedSnapshot_MatchesExportSnapshot()
    {
        var completedA = MakeDummySnapshot(ScanCompletionState.Completed);
        var partialB = MakeDummySnapshot(ScanCompletionState.Partial);
        var thirdStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = 0;

        using var controller = new ScanSessionController(async (_, _, _, ct) =>
        {
            return Interlocked.Increment(ref call) switch
            {
                1 => completedA,
                2 => partialB,
                _ => await WaitUntilCancelledAsync(thirdStarted, ct)
            };
        });

        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        await controller.StartScanAsync(scope);
        await controller.StartScanAsync(scope);

        var scanC = controller.StartScanAsync(scope);
        await thirdStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await controller.CancelAsync();
        await scanC;

        var exportDir = Path.Combine(Path.GetTempPath(), "ZipModLens_ExportMatch_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(exportDir);
        try
        {
            var exportPath = Path.Combine(exportDir, "displayed.json");
            SnapshotExporter.ExportJson(controller.DisplayedSnapshot!, exportPath);

            using var doc = JsonDocument.Parse(File.ReadAllText(exportPath));
            Assert.Equal(completedA.ScanId.ToString(), doc.RootElement.GetProperty("scanId").GetString());
            Assert.Equal("Completed", doc.RootElement.GetProperty("completionState").GetString());
        }
        finally
        {
            if (Directory.Exists(exportDir))
            {
                Directory.Delete(exportDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ImmediateRestart_DiscardsStaleCallbacks()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondSnapshot = MakeDummySnapshot(ScanCompletionState.Completed);
        var received = new ConcurrentQueue<ScanProgress>();
        var call = 0;

        using var controller = new ScanSessionController(async (_, _, progress, ct) =>
        {
            var idx = Interlocked.Increment(ref call);
            if (idx == 1)
            {
                firstStarted.TrySetResult();
                using var reg = ct.Register(() => releaseFirst.TrySetResult());
                await releaseFirst.Task;
                // Attempt to emit stale progress after cancellation/superseding
                progress?.Report(new ScanProgress(Guid.NewGuid(), "STALE_PHASE", 1, 10));
                ct.ThrowIfCancellationRequested();
            }

            progress?.Report(new ScanProgress(secondSnapshot.ScanId, "ACTIVE_PHASE", 1, 1));
            return secondSnapshot;
        });

        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        var progressSink = new SyncProgress<ScanProgress>(p => received.Enqueue(p));

        var firstTask = controller.StartScanAsync(scope, progressSink);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var secondOutcome = await controller.StartScanAsync(scope, progressSink);
        await firstTask;

        Assert.Equal(ScanCompletionState.Completed, secondOutcome.State);
        Assert.DoesNotContain(received, static p => p.Phase == "STALE_PHASE");
        Assert.Contains(received, static p => p.Phase == "ACTIVE_PHASE");
    }

    [Fact]
    public async Task ConcurrentRestarts_OnlyLatestSessionPublishesResults()
    {
        var activeWorkers = 0;
        var maxObservedConcurrentWorkers = 0;
        var snapshots = Enumerable.Range(0, 5)
            .Select(_ => MakeDummySnapshot(ScanCompletionState.Completed))
            .ToArray();
        var call = -1;

        using var controller = new ScanSessionController(async (_, _, _, ct) =>
        {
            var idx = Interlocked.Increment(ref call);
            var concurrent = Interlocked.Increment(ref activeWorkers);
            var observedMax = Volatile.Read(ref maxObservedConcurrentWorkers);
            while (concurrent > observedMax
                   && Interlocked.CompareExchange(ref maxObservedConcurrentWorkers, concurrent, observedMax) != observedMax)
            {
                observedMax = Volatile.Read(ref maxObservedConcurrentWorkers);
            }

            try
            {
                await Task.Yield();
                ct.ThrowIfCancellationRequested();
                return snapshots[Math.Min(idx, snapshots.Length - 1)];
            }
            finally
            {
                Interlocked.Decrement(ref activeWorkers);
            }
        });

        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        var tasks = Enumerable.Range(0, 5)
            .Select(_ => controller.StartScanAsync(scope))
            .ToArray();

        var outcomes = await Task.WhenAll(tasks);

        Assert.Equal(1, maxObservedConcurrentWorkers);
        var latestOutcome = outcomes.OrderByDescending(static o => o.Sequence).First();
        Assert.Equal(ScanCompletionState.Completed, latestOutcome.State);
        Assert.NotNull(latestOutcome.Snapshot);
        Assert.Same(latestOutcome.Snapshot, controller.DisplayedSnapshot);
        Assert.False(controller.IsScanning);
    }

    private static async Task<ScanSnapshot> WaitUntilCancelledAsync(TaskCompletionSource started, CancellationToken ct)
    {
        started.TrySetResult();
        await Task.Delay(Timeout.Infinite, ct);
        return MakeDummySnapshot(ScanCompletionState.Completed);
    }

    private static ScanSnapshot MakeDummySnapshot(ScanCompletionState state) =>
        new(
            ScanId: Guid.NewGuid(),
            CompletedAtUtc: DateTimeOffset.UtcNow,
            Scope: new ScanScope(null, "mods", "chara"),
            CompletionState: state,
            ModFileCounts: new FileCounts(0, 0, 0, 0),
            CardFileCounts: new FileCounts(0, 0, 0, 0),
            ModFiles: [],
            CardFiles: [],
            Decisions: [],
            ReverseIndex: [],
            ScanDiagnostics: []);

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
