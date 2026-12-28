using ZipModLens.Core.Domain;
using ZipModLens.Core.Scanning;
using ZipModLens.Core.Tests.Fixtures;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class ConcurrencyBoundsTests : IDisposable
{
    private readonly string _tempRoot;

    public ConcurrencyBoundsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ZipModLens_FIX04_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "mods"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "UserData", "chara"));
        SeedCorpus();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task SingleWorkerAndParallelWorkers_ProduceEquivalentResults()
    {
        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);

        var seq1 = await ScanCoordinator.RunAsync(scope, null, new ScanConcurrencyOptions(1, 1, 1, ScanSchedulingMode.Sequential));
        var par4 = await ScanCoordinator.RunAsync(scope, null, new ScanConcurrencyOptions(4, 4, 4, ScanSchedulingMode.Concurrent));
        var par8 = await ScanCoordinator.RunAsync(scope, null, new ScanConcurrencyOptions(8, 8, 8, ScanSchedulingMode.Concurrent));
        var par16 = await ScanCoordinator.RunAsync(scope, null, new ScanConcurrencyOptions(16, 16, 16, ScanSchedulingMode.Concurrent));

        AssertCanonicalEquivalent(seq1, par4);
        AssertCanonicalEquivalent(seq1, par8);
        AssertCanonicalEquivalent(seq1, par16);
    }

    [Fact]
    public async Task GlobalConcurrencyLimit_IsRespected()
    {
        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        const int maxTotal = 3;
        var active = 0;
        var peak = 0;

        void Enter()
        {
            var current = Interlocked.Increment(ref active);
            UpdatePeak(ref peak, current);
            Thread.SpinWait(50_000);
        }

        void Exit() => Interlocked.Decrement(ref active);

        await ScanCoordinator.RunCoreAsync(
            scope,
            limits: null,
            new ScanConcurrencyOptions(maxTotal, MaxModConcurrency: 8, MaxCardConcurrency: 8, ScanSchedulingMode.Concurrent),
            progress: null,
            onEnterMod: Enter,
            onExitMod: Exit,
            onEnterCard: Enter,
            onExitCard: Exit,
            CancellationToken.None);

        Assert.Equal(0, active);
        Assert.InRange(peak, 1, maxTotal);
    }

    [Fact]
    public async Task ModConcurrencyLimit_IsRespected()
    {
        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        const int maxMod = 2;
        var activeMod = 0;
        var peakMod = 0;

        await ScanCoordinator.RunCoreAsync(
            scope,
            limits: null,
            new ScanConcurrencyOptions(MaxTotalConcurrency: 8, MaxModConcurrency: maxMod, MaxCardConcurrency: 4, ScanSchedulingMode.Concurrent),
            progress: null,
            onEnterMod: () =>
            {
                UpdatePeak(ref peakMod, Interlocked.Increment(ref activeMod));
                Thread.SpinWait(50_000);
            },
            onExitMod: () => Interlocked.Decrement(ref activeMod),
            onEnterCard: null,
            onExitCard: null,
            CancellationToken.None);

        Assert.Equal(0, activeMod);
        Assert.InRange(peakMod, 1, maxMod);
    }

    [Fact]
    public async Task CardConcurrencyLimit_IsRespected()
    {
        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        const int maxCard = 2;
        var activeCard = 0;
        var peakCard = 0;

        await ScanCoordinator.RunCoreAsync(
            scope,
            limits: null,
            new ScanConcurrencyOptions(MaxTotalConcurrency: 8, MaxModConcurrency: 4, MaxCardConcurrency: maxCard, ScanSchedulingMode.Concurrent),
            progress: null,
            onEnterMod: null,
            onExitMod: null,
            onEnterCard: () =>
            {
                UpdatePeak(ref peakCard, Interlocked.Increment(ref activeCard));
                Thread.SpinWait(50_000);
            },
            onExitCard: () => Interlocked.Decrement(ref activeCard),
            CancellationToken.None);

        Assert.Equal(0, activeCard);
        Assert.InRange(peakCard, 1, maxCard);
    }

    [Fact]
    public async Task Cancellation_ReleasesWorkerResources()
    {
        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        using var cts = new CancellationTokenSource();
        var active = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await ScanCoordinator.RunCoreAsync(
                scope,
                limits: null,
                new ScanConcurrencyOptions(4, 4, 4, ScanSchedulingMode.Concurrent),
                progress: null,
                onEnterMod: () =>
                {
                    Interlocked.Increment(ref active);
                    cts.Cancel();
                },
                onExitMod: () => Interlocked.Decrement(ref active),
                onEnterCard: () => Interlocked.Increment(ref active),
                onExitCard: () => Interlocked.Decrement(ref active),
                cts.Token);
        });

        Assert.Equal(0, active);
    }

    [Fact]
    public async Task ParallelScan_PreservesDeterministicOrdering()
    {
        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        var baseline = await ScanCoordinator.RunAsync(scope, null, new ScanConcurrencyOptions(1, 1, 1, ScanSchedulingMode.Sequential));

        for (var run = 0; run < 5; run++)
        {
            var parallel = await ScanCoordinator.RunAsync(scope, null, new ScanConcurrencyOptions(8, 8, 8, ScanSchedulingMode.Concurrent));
            Assert.Equal(baseline.ModFiles.Select(static f => f.RelativePath), parallel.ModFiles.Select(static f => f.RelativePath));
            Assert.Equal(baseline.CardFiles.Select(static f => f.RelativePath), parallel.CardFiles.Select(static f => f.RelativePath));
            Assert.Equal(
                baseline.Decisions.Select(static d => (d.CardRelativePath, d.Reference.SourceOrdinal, d.Outcome)),
                parallel.Decisions.Select(static d => (d.CardRelativePath, d.Reference.SourceOrdinal, d.Outcome)));
            Assert.Equal(
                baseline.ReverseIndex.Select(static r => (r.NormalizedModId, r.DistinctCardCount, r.TotalReferenceCount)),
                parallel.ReverseIndex.Select(static r => (r.NormalizedModId, r.DistinctCardCount, r.TotalReferenceCount)));
        }
    }

    [Fact]
    public async Task RepeatedScans_DoNotRetainUnboundedBuffers()
    {
        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        var options = new ScanConcurrencyOptions(4, 4, 4, ScanSchedulingMode.Concurrent);

        for (var i = 0; i < 6; i++)
        {
            var snap = await ScanCoordinator.RunAsync(scope, null, options);
            Assert.Equal(28, snap.ModFileCounts.Attempted);
            Assert.Equal(24, snap.CardFileCounts.Attempted);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var heapMb = GC.GetTotalMemory(forceFullCollection: true) / (1024.0 * 1024.0);
        Assert.True(heapMb < 256.0, $"Unexpectedly high retained managed heap after repeated scans: {heapMb:F1} MiB");
    }

    private void SeedCorpus()
    {
        var modsDir = Path.Combine(_tempRoot, "mods");
        var charaDir = Path.Combine(_tempRoot, "UserData", "chara");

        for (var i = 0; i < 24; i++)
        {
            var zip = SyntheticZipmodBuilder.BuildZip(
                ("manifest.xml", $"<manifest schema-ver=\"1\"><guid>com.conc.mod{i:D2}</guid><name>Mod {i}</name></manifest>"),
                ("abdata/list/characustom/00/items.csv", "240\n0\npath\nID,Name\n0,Zero\n1,One\n"));
            File.WriteAllBytes(Path.Combine(modsDir, $"mod_{i:D2}.zipmod"), zip);
        }

        // Add duplicate, incompatible, and corrupt mods
        for (var i = 0; i < 2; i++)
        {
            var dup = SyntheticZipmodBuilder.BuildZip(
                ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.conc.dup</guid></manifest>"),
                ("abdata/list/characustom/00/items.csv", "240\n0\npath\nID,Name\n1,Dup\n"));
            File.WriteAllBytes(Path.Combine(modsDir, $"dup_{i}.zipmod"), dup);
        }

        File.WriteAllBytes(
            Path.Combine(modsDir, "incompat.zipmod"),
            SyntheticZipmodBuilder.BuildZip(("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.conc.kk</guid><game>Koikatsu</game></manifest>")));
        File.WriteAllBytes(Path.Combine(modsDir, "corrupt.zipmod"), [0xDE, 0xAD, 0xBE, 0xEF]);

        for (var i = 0; i < 22; i++)
        {
            var card = SyntheticCardBuilder.BuildHs2Card(
                [
                    ("Parameter2", "0.0.0", [1]),
                    ("KKEx", "3", SyntheticCardBuilder.EncodeKkexWithUar([
                        SyntheticCardBuilder.EncodeResolveInfo($"com.conc.mod{i % 24:D2}", 240, 0, 1000001, "ChaFileBody.skinId"),
                        SyntheticCardBuilder.EncodeResolveInfo($"com.conc.mod{(i + 1) % 24:D2}", 240, 99, 1000002, "ChaFileBody.detailId"),
                        SyntheticCardBuilder.EncodeResolveInfo("com.conc.dup", 240, 1, 1000003, "ChaFileFace.eyebrowId"),
                        SyntheticCardBuilder.EncodeResolveInfo("com.conc.kk", 240, 1, 1000004, "ChaFileFace.eyelashesId"),
                        SyntheticCardBuilder.EncodeResolveInfo("com.conc.missing", 314, 1, 1000005, "MakeupInfo.PaintID1")
                    ]))
                ]);
            File.WriteAllBytes(Path.Combine(charaDir, $"card_{i:D2}.png"), card);
        }

        File.WriteAllBytes(Path.Combine(charaDir, "image_only_1.png"), SyntheticCardBuilder.BuildMinimalPng());
        File.WriteAllBytes(Path.Combine(charaDir, "image_only_2.png"), SyntheticCardBuilder.BuildMinimalPng());
    }

    private static void UpdatePeak(ref int peak, int candidate)
    {
        var current = Volatile.Read(ref peak);
        while (candidate > current && Interlocked.CompareExchange(ref peak, candidate, current) != current)
        {
            current = Volatile.Read(ref peak);
        }
    }

    private static void AssertCanonicalEquivalent(ScanSnapshot expected, ScanSnapshot actual)
    {
        Assert.Equal(expected.CompletionState, actual.CompletionState);
        Assert.Equal(expected.Completeness, actual.Completeness);
        Assert.Equal(expected.ModFileCounts, actual.ModFileCounts);
        Assert.Equal(expected.CardFileCounts, actual.CardFileCounts);

        Assert.Equal(
            expected.ModFiles.Select(static f => (f.RelativePath, f.Status, f.Value?.Manifest.NormalizedGuid, f.Value?.IsDuplicateGuid)),
            actual.ModFiles.Select(static f => (f.RelativePath, f.Status, f.Value?.Manifest.NormalizedGuid, f.Value?.IsDuplicateGuid)));

        Assert.Equal(
            expected.CardFiles.Select(static f => (f.RelativePath, f.Status, f.Value?.UarPresence, f.Value?.References.Length)),
            actual.CardFiles.Select(static f => (f.RelativePath, f.Status, f.Value?.UarPresence, f.Value?.References.Length)));

        Assert.Equal(
            expected.Decisions.Select(static d => (
                d.CardRelativePath,
                d.Reference.NormalizedModId,
                d.Reference.CategoryNo,
                d.Reference.Slot,
                d.Reference.SourceOrdinal,
                d.Outcome,
                d.IsProvisional,
                string.Join("|", d.EvidenceProviderPaths),
                string.Join("|", d.DiagnosticCodes))),
            actual.Decisions.Select(static d => (
                d.CardRelativePath,
                d.Reference.NormalizedModId,
                d.Reference.CategoryNo,
                d.Reference.Slot,
                d.Reference.SourceOrdinal,
                d.Outcome,
                d.IsProvisional,
                string.Join("|", d.EvidenceProviderPaths),
                string.Join("|", d.DiagnosticCodes))));

        Assert.Equal(
            expected.ReverseIndex.Select(static r => (r.NormalizedModId, r.DistinctCardCount, r.TotalReferenceCount)),
            actual.ReverseIndex.Select(static r => (r.NormalizedModId, r.DistinctCardCount, r.TotalReferenceCount)));
    }
}
