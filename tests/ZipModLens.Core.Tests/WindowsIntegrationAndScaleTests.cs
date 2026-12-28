using System.Diagnostics;
using System.Security.Cryptography;
using ZipModLens.Core.Domain;
using ZipModLens.Core.Export;
using ZipModLens.Core.Scanning;
using ZipModLens.Core.Tests.Fixtures;
using Xunit;
using Xunit.Abstractions;

namespace ZipModLens.Core.Tests;

/// <summary>
/// Marks an optional local integration test that is explicitly reported as Skipped
/// unless <c>ZIPMODLENS_PRIVATE_SAMPLES_DIR</c> points to an existing external directory.
/// </summary>
public sealed class PrivateSampleFactAttribute : FactAttribute
{
    public const string EnvVarName = "ZIPMODLENS_PRIVATE_SAMPLES_DIR";

    public PrivateSampleFactAttribute()
    {
        var path = Environment.GetEnvironmentVariable(EnvVarName);
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            Skip = $"Optional private sample test skipped: environment variable '{EnvVarName}' is not set to an existing directory.";
        }
    }
}

public sealed class WindowsIntegrationAndScaleTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly string _tempRoot;
    private readonly string _gameRoot;
    private readonly string _exportDir;

    public WindowsIntegrationAndScaleTests(ITestOutputHelper output)
    {
        _output = output;
        _tempRoot = Path.Combine(Path.GetTempPath(), "ZipModLens_T22_" + Guid.NewGuid().ToString("N"));
        _gameRoot = Path.Combine(_tempRoot, "HS2_Scale");
        _exportDir = Path.Combine(_tempRoot, "Exports");

        Directory.CreateDirectory(Path.Combine(_gameRoot, "mods"));
        Directory.CreateDirectory(Path.Combine(_gameRoot, "UserData", "chara"));
        Directory.CreateDirectory(_exportDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ScaleCorpus_ReadOnlyHashesUnchanged_AndMeasurementsRecorded()
    {
        var modsDir = Path.Combine(_gameRoot, "mods");
        var charaDir = Path.Combine(_gameRoot, "UserData", "chara");

        const int validModCount = 100;
        const int validCardCount = 100;

        // Generate 100 valid HS2 zipmods (5 slots each) + 5 incompatible + 2 duplicate + 3 corrupt
        for (var i = 0; i < validModCount; i++)
        {
            var guid = $"com.scale.mod{i:D3}";
            var csv = "240\n0\npath\nID,Name\n0,Item0\n1,Item1\n2,Item2\n3,Item3\n4,Item4\n";
            var zip = SyntheticZipmodBuilder.BuildZip(
                ("manifest.xml", $"<manifest schema-ver=\"1\"><guid>{guid}</guid><name>Mod {i}</name><version>1.0</version></manifest>"),
                ("abdata/list/characustom/00/items.csv", csv));
            File.WriteAllBytes(Path.Combine(modsDir, $"mod_{i:D3}.zipmod"), zip);
        }

        for (var i = 0; i < 5; i++)
        {
            var zip = SyntheticZipmodBuilder.BuildZip(
                ("manifest.xml", $"<manifest schema-ver=\"1\"><guid>com.kk.incompat{i}</guid><game>Koikatsu</game></manifest>"));
            File.WriteAllBytes(Path.Combine(modsDir, $"kk_{i}.zipmod"), zip);
        }

        for (var i = 0; i < 2; i++)
        {
            var zip = SyntheticZipmodBuilder.BuildZip(
                ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.scale.duplicate</guid></manifest>"),
                ("abdata/list/characustom/00/items.csv", "240\n0\npath\nID,Name\n1,Dup\n"));
            File.WriteAllBytes(Path.Combine(modsDir, $"dup_{i}.zipmod"), zip);
        }

        for (var i = 0; i < 3; i++)
        {
            File.WriteAllBytes(Path.Combine(modsDir, $"corrupt_{i}.zipmod"), [0xDE, 0xAD, 0xBE, 0xEF]);
        }

        // Generate 100 valid HS2 cards (7 UAR references each = 700 refs) + 5 image-only PNGs
        for (var c = 0; c < validCardCount; c++)
        {
            var records = new List<byte[]>
            {
                SyntheticCardBuilder.EncodeResolveInfo($"com.scale.mod{c % validModCount:D3}", 240, 0, 100000001, "outfit.ChaFileClothes.ClothesTop"),
                SyntheticCardBuilder.EncodeResolveInfo($"com.scale.mod{(c + 1) % validModCount:D3}", 240, 1, 100000002, "outfit.ChaFileClothes.ClothesBot"),
                SyntheticCardBuilder.EncodeResolveInfo($"com.scale.mod{(c + 2) % validModCount:D3}", 240, 2, 100000003, "outfit.ChaFileClothes.ClothesShoes"),
                SyntheticCardBuilder.EncodeResolveInfo($"com.scale.mod{(c + 3) % validModCount:D3}", 240, 99, 100000004, "ChaFileFace.eyebrowId"),
                SyntheticCardBuilder.EncodeResolveInfo("com.scale.duplicate", 240, 1, 100000005, "ChaFileFace.eyelashesId"),
                SyntheticCardBuilder.EncodeResolveInfo("com.kk.incompat0", 240, 1, 100000006, "ChaFileBody.skinId"),
                SyntheticCardBuilder.EncodeResolveInfo($"com.scale.missing{c % 10}", 314, 706, 100000007, "MakeupInfo.PaintID1")
            };

            var kkex = SyntheticCardBuilder.EncodeKkexWithUar(records, unrelatedPluginCount: 6);
            var card = SyntheticCardBuilder.BuildHs2Card(
                [
                    ("Parameter2", "0.0.0", [1, 2, 3]),
                    ("KKEx", "3", kkex)
                ]);
            File.WriteAllBytes(Path.Combine(charaDir, $"card_{c:D3}.png"), card);
        }

        for (var i = 0; i < 5; i++)
        {
            File.WriteAllBytes(Path.Combine(charaDir, $"image_only_{i}.png"), SyntheticCardBuilder.BuildMinimalPng());
        }

        // Capture SHA-256 hashes of every input file BEFORE scan
        var hashesBefore = ComputeDirectoryHashes(_gameRoot);
        Assert.Equal(215, hashesBefore.Count);

        var sw = Stopwatch.StartNew();
        var scope = ScanCoordinator.CreateScopeFromGameRoot(_gameRoot);
        var snapshot = await ScanCoordinator.RunAsync(scope);
        sw.Stop();

        // Export JSON and CSV outside game tree
        var jsonPath = Path.Combine(_exportDir, "scale.json");
        var csvPath = Path.Combine(_exportDir, "scale.csv");
        SnapshotExporter.ExportJson(snapshot, jsonPath);
        SnapshotExporter.ExportCsv(snapshot, csvPath);

        // Capture SHA-256 hashes of every input file AFTER scan + export
        var hashesAfter = ComputeDirectoryHashes(_gameRoot);
        Assert.Equal(hashesBefore.Count, hashesAfter.Count);
        foreach (var (path, hash) in hashesBefore)
        {
            Assert.True(hashesAfter.TryGetValue(path, out var afterHash), $"File vanished: {path}");
            Assert.Equal(hash, afterHash);
        }

        var peakMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024.0 * 1024.0);
        _output.WriteLine($"T22 Scale Corpus: mods={snapshot.ModFileCounts.Attempted} (ok={snapshot.ModFileCounts.Succeeded}, fail={snapshot.ModFileCounts.Failed}), cards={snapshot.CardFileCounts.Attempted} (ok={snapshot.CardFileCounts.Succeeded}, fail={snapshot.CardFileCounts.Failed}), refs={snapshot.Decisions.Length}, wallMs={sw.ElapsedMilliseconds}, peakWorkingSetMB={peakMb:F1}");

        Assert.Equal(ScanCompletionState.Partial, snapshot.CompletionState);
        Assert.Equal(110, snapshot.ModFileCounts.Attempted);
        Assert.Equal(107, snapshot.ModFileCounts.Succeeded);
        Assert.Equal(3, snapshot.ModFileCounts.Failed);
        Assert.Equal(105, snapshot.CardFileCounts.Attempted);
        Assert.Equal(100, snapshot.CardFileCounts.Succeeded);
        Assert.Equal(5, snapshot.CardFileCounts.Failed);
        Assert.Equal(700, snapshot.Decisions.Length);
        Assert.True(File.Exists(jsonPath));
        Assert.True(File.Exists(csvPath));
    }

    [Fact]
    public async Task MalformedCorpus_AllFailuresIsolatedWithoutUnhandledExceptions()
    {
        var modsDir = Path.Combine(_gameRoot, "mods");
        var charaDir = Path.Combine(_gameRoot, "UserData", "chara");

        File.WriteAllBytes(Path.Combine(modsDir, "01_corrupt.zipmod"), [0x00, 0x01, 0x02]);
        File.WriteAllBytes(Path.Combine(modsDir, "02_dtd.zipmod"),
            SyntheticZipmodBuilder.BuildZip(("manifest.xml", "<!DOCTYPE a [<!ENTITY x \"y\">]><manifest schema-ver=\"1\"><guid>a</guid></manifest>")));
        File.WriteAllBytes(Path.Combine(modsDir, "03_missing_guid.zipmod"),
            SyntheticZipmodBuilder.BuildZip(("manifest.xml", "<manifest schema-ver=\"1\"><name>NoGuid</name></manifest>")));

        File.WriteAllBytes(Path.Combine(charaDir, "01_truncated.png"), SyntheticCardBuilder.BuildMinimalPng()[..^6]);
        File.WriteAllBytes(Path.Combine(charaDir, "02_kkex_v2.png"), SyntheticCardBuilder.BuildHs2Card([("KKEx", "2", [0x80])]));
        File.WriteAllBytes(Path.Combine(charaDir, "03_overlap.png"),
            SyntheticCardBuilder.BuildHs2CardFromRawDirectory(
                [new("A", "1", 0, 10), new("B", "1", 5, 10)],
                new byte[20]));

        var snapshot = await ScanCoordinator.RunAsync(ScanCoordinator.CreateScopeFromGameRoot(_gameRoot));

        Assert.Equal(ScanCompletionState.Partial, snapshot.CompletionState);
        Assert.Equal(3, snapshot.ModFileCounts.Failed);
        Assert.Equal(3, snapshot.CardFileCounts.Failed);
        Assert.Empty(snapshot.Decisions);
    }

    [Fact]
    public async Task CancellationLatency_StopsWorkerPromptly()
    {
        var modsDir = Path.Combine(_gameRoot, "mods");
        for (var i = 0; i < 60; i++)
        {
            var zip = SyntheticZipmodBuilder.BuildZip(
                ("manifest.xml", $"<manifest schema-ver=\"1\"><guid>com.cancel.mod{i}</guid></manifest>"));
            File.WriteAllBytes(Path.Combine(modsDir, $"m_{i:D3}.zipmod"), zip);
        }

        using var controller = new ScanSessionController();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new DirectProgress<ScanProgress>(_ => started.TrySetResult());

        var scanTask = controller.StartScanAsync(ScanCoordinator.CreateScopeFromGameRoot(_gameRoot), progress);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var sw = Stopwatch.StartNew();
        await controller.CancelAsync();
        var outcome = await scanTask;
        sw.Stop();

        _output.WriteLine($"T22 Cancellation latency: {sw.ElapsedMilliseconds} ms (state={outcome.State})");
        Assert.True(sw.ElapsedMilliseconds < 2000, $"Cancellation took too long: {sw.ElapsedMilliseconds} ms");
    }

    private sealed class DirectProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    [PrivateSampleFact]
    public async Task PrivateLocalSamples_ReadOnlyHashCheckAndScan()
    {
        var privateRoot = Environment.GetEnvironmentVariable(PrivateSampleFactAttribute.EnvVarName)!;
        var hashesBefore = ComputeDirectoryHashes(privateRoot);

        var scope = ScanCoordinator.CreateScopeFromGameRoot(privateRoot);
        var snapshot = await ScanCoordinator.RunAsync(scope);

        var hashesAfter = ComputeDirectoryHashes(privateRoot);
        Assert.Equal(hashesBefore.Count, hashesAfter.Count);
        foreach (var (path, hash) in hashesBefore)
        {
            Assert.Equal(hash, hashesAfter[path]);
        }

        _output.WriteLine($"Private scan completed: state={snapshot.CompletionState}, mods={snapshot.ModFileCounts.Attempted}, cards={snapshot.CardFileCounts.Attempted}, refs={snapshot.Decisions.Length}");
    }

    private static Dictionary<string, string> ComputeDirectoryHashes(string root)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            using var stream = File.OpenRead(file);
            var hash = SHA256.HashData(stream);
            map[file] = Convert.ToHexString(hash);
        }

        return map;
    }
}
