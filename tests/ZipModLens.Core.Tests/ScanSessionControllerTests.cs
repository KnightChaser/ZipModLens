using ZipModLens.Core.Domain;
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
        var progressEvents = new List<ScanProgress>();
        var progress = new SyncProgress<ScanProgress>(p => progressEvents.Add(p));

        var outcome = await controller.StartScanAsync(ScanCoordinator.CreateScopeFromGameRoot(_tempRoot), progress);

        Assert.Equal(ScanCompletionState.Completed, outcome.State);
        Assert.NotNull(outcome.Snapshot);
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
        await startedSecond.Task;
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
        await firstStarted.Task;

        // Immediately start a second scan without manual cancel
        var secondOutcome = await controller.StartScanAsync(scope);
        var firstOutcome = await firstTask;

        Assert.Equal(ScanCompletionState.Cancelled, firstOutcome.State);
        Assert.Equal(ScanCompletionState.Completed, secondOutcome.State);
        Assert.Same(secondSnapshot, controller.CurrentSnapshot);
        Assert.Same(secondSnapshot, controller.PreviousCompletedSnapshot);
        Assert.False(controller.IsScanning);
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
