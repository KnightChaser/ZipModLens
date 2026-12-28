using System.Text.Json;
using ZipModLens.Core.Domain;
using ZipModLens.Core.Export;
using ZipModLens.Core.Scanning;
using ZipModLens.Core.Tests.Fixtures;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class SnapshotExporterTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _gameRoot;
    private readonly string _exportDir;

    public SnapshotExporterTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ZipModLens_T21_" + Guid.NewGuid().ToString("N"));
        _gameRoot = Path.Combine(_tempRoot, "HS2");
        _exportDir = Path.Combine(_tempRoot, "HS2_exports");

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
    public async Task ExportJsonAndCsv_NeutralizesCsvFormulasWhilePreservingRawJsonAndFailedRows()
    {
        // Formula-prefixed GUID and broken archive to verify both formula neutralization and diagnostic-only rows
        var formulaGuid = "=cmd|'/C calc'!A0";
        var card = SyntheticCardBuilder.BuildHs2Card(
            [
                ("Parameter2", "0.0.0", [1]),
                ("KKEx", "3", SyntheticCardBuilder.EncodeKkexWithUar([
                    SyntheticCardBuilder.EncodeResolveInfo(formulaGuid, 240, 1, 100001001, "+Prop, \"Quoted\"")
                ]))
            ]);

        File.WriteAllBytes(Path.Combine(_gameRoot, "UserData", "chara", "formula.png"), card);
        File.WriteAllBytes(Path.Combine(_gameRoot, "UserData", "chara", "image_only.png"), SyntheticCardBuilder.BuildMinimalPng());
        File.WriteAllBytes(Path.Combine(_gameRoot, "mods", "corrupt.zipmod"), [0x01, 0x02]);

        var scope = ScanCoordinator.CreateScopeFromGameRoot(_gameRoot);
        var snapshot = await ScanCoordinator.RunAsync(scope);

        var jsonPath = Path.Combine(_exportDir, "report.json");
        var csvPath = Path.Combine(_exportDir, "report.csv");

        SnapshotExporter.ExportJson(snapshot, jsonPath);
        SnapshotExporter.ExportCsv(snapshot, csvPath);

        // Verify JSON preserves schemaVersion 1 and raw unescaped formula value
        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        Assert.Equal(1, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("Partial", doc.RootElement.GetProperty("completionState").GetString());
        var firstDecisionModId = doc.RootElement
            .GetProperty("decisions")[0]
            .GetProperty("reference")
            .GetProperty("rawModId")
            .GetString();
        Assert.Equal(formulaGuid, firstDecisionModId);

        // Verify CSV neutralizes formula prefixes and includes diagnostic-only rows for failed files
        var csvLines = File.ReadAllLines(csvPath);
        Assert.Equal("scanState,cardPath,modId,categoryNo,slot,property,outcome,providerPath,diagnosticCode", csvLines[0]);
        Assert.Contains($"\"'{formulaGuid}\"", csvLines[1], StringComparison.Ordinal);
        Assert.Contains("\"'+" + "Prop, \"\"Quoted\"\"\"", csvLines[1], StringComparison.Ordinal);
        Assert.Contains(csvLines, static l => l.Contains("\"CardFailed\"", StringComparison.Ordinal) && l.Contains("ImageOnlyPng", StringComparison.Ordinal));
        Assert.Contains(csvLines, static l => l.Contains("\"ModFailed\"", StringComparison.Ordinal) && l.Contains("InvalidArchive", StringComparison.Ordinal));

        // Verify no leftover temp files
        Assert.Empty(Directory.GetFiles(_exportDir, "*.tmp"));
    }

    [Fact]
    public void EnsureOutsideInputTrees_RejectsPathsInsideInputsAndAllowsSiblingExportDir()
    {
        var scope = ScanCoordinator.CreateScopeFromGameRoot(_gameRoot);

        Assert.Throws<InvalidOperationException>(() =>
            SnapshotExporter.EnsureOutsideInputTrees(Path.Combine(_gameRoot, "report.json"), scope));
        Assert.Throws<InvalidOperationException>(() =>
            SnapshotExporter.EnsureOutsideInputTrees(Path.Combine(_gameRoot, "mods", "report.csv"), scope));
        Assert.Throws<InvalidOperationException>(() =>
            SnapshotExporter.EnsureOutsideInputTrees(Path.Combine(_gameRoot, "UserData", "chara", "report.csv"), scope));

        // Sibling directory sharing prefix "HS2" must be allowed
        SnapshotExporter.EnsureOutsideInputTrees(Path.Combine(_exportDir, "report.json"), scope);
    }

    [Fact]
    public async Task ExportJsonAsync_ProducesValidJson()
    {
        var snapshot = await CreateSampleSnapshotAsync();
        var jsonPath = Path.Combine(_exportDir, "async.json");

        await SnapshotExporter.ExportJsonAsync(snapshot, jsonPath);

        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(jsonPath));
        Assert.Equal(snapshot.ScanId.ToString(), doc.RootElement.GetProperty("scanId").GetString());
        Assert.Empty(Directory.GetFiles(_exportDir, "*.tmp"));
    }

    [Fact]
    public async Task ExportCsvAsync_ProducesValidCsv()
    {
        var snapshot = await CreateSampleSnapshotAsync();
        var csvPath = Path.Combine(_exportDir, "async.csv");

        await SnapshotExporter.ExportCsvAsync(snapshot, csvPath);

        var lines = await File.ReadAllLinesAsync(csvPath);
        Assert.Equal("scanState,cardPath,modId,categoryNo,slot,property,outcome,providerPath,diagnosticCode", lines[0]);
        Assert.True(lines.Length >= 2);
        Assert.Empty(Directory.GetFiles(_exportDir, "*.tmp"));
    }

    [Fact]
    public async Task CancelledExport_PreservesExistingDestination()
    {
        var snapshot = await CreateSampleSnapshotAsync();
        var jsonPath = Path.Combine(_exportDir, "existing.json");
        var csvPath = Path.Combine(_exportDir, "existing.csv");
        await File.WriteAllTextAsync(jsonPath, "{\"original\":true}");
        await File.WriteAllTextAsync(csvPath, "original-csv");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SnapshotExporter.ExportJsonAsync(snapshot, jsonPath, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SnapshotExporter.ExportCsvAsync(snapshot, csvPath, cts.Token));

        Assert.Equal("{\"original\":true}", await File.ReadAllTextAsync(jsonPath));
        Assert.Equal("original-csv", await File.ReadAllTextAsync(csvPath));
    }

    [Fact]
    public async Task FailedExport_PreservesExistingDestination()
    {
        var snapshot = await CreateSampleSnapshotAsync();
        var destination = Path.Combine(_exportDir, "preserved.json");
        await File.WriteAllTextAsync(destination, "{\"keep\":1}");

        // Reject writing inside game root without touching existing external destination
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SnapshotExporter.ExportJsonAsync(snapshot, Path.Combine(_gameRoot, "forbidden.json")));

        Assert.Equal("{\"keep\":1}", await File.ReadAllTextAsync(destination));
    }

    [Fact]
    public async Task CancelledExport_RemovesTemporaryFile()
    {
        var snapshot = await CreateSampleSnapshotAsync();
        var jsonPath = Path.Combine(_exportDir, "cancel_cleanup.json");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SnapshotExporter.ExportJsonAsync(snapshot, jsonPath, cts.Token));

        Assert.False(File.Exists(jsonPath));
        Assert.Empty(Directory.GetFiles(_exportDir, "*.tmp"));
    }

    [Fact]
    public async Task ExportDuringRescan_UsesCapturedSnapshot()
    {
        var firstSnapshot = await CreateSampleSnapshotAsync();
        var firstPath = Path.Combine(_exportDir, "first.json");

        // Start exporting captured firstSnapshot concurrently with a new scan producing a different ScanId
        var exportTask = SnapshotExporter.ExportJsonAsync(firstSnapshot, firstPath);
        var rescanTask = ScanCoordinator.RunAsync(ScanCoordinator.CreateScopeFromGameRoot(_gameRoot));

        await Task.WhenAll(exportTask, rescanTask);
        var secondSnapshot = await rescanTask;

        Assert.NotEqual(firstSnapshot.ScanId, secondSnapshot.ScanId);
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(firstPath));
        Assert.Equal(firstSnapshot.ScanId.ToString(), doc.RootElement.GetProperty("scanId").GetString());
    }

    [Fact]
    public async Task RepeatedExport_DoesNotMixSnapshots()
    {
        var snapA = await CreateSampleSnapshotAsync();
        var snapB = await CreateSampleSnapshotAsync();
        var pathA = Path.Combine(_exportDir, "a.json");
        var pathB = Path.Combine(_exportDir, "b.json");

        await Task.WhenAll(
            SnapshotExporter.ExportJsonAsync(snapA, pathA),
            SnapshotExporter.ExportJsonAsync(snapB, pathB));

        using var docA = JsonDocument.Parse(await File.ReadAllTextAsync(pathA));
        using var docB = JsonDocument.Parse(await File.ReadAllTextAsync(pathB));
        Assert.Equal(snapA.ScanId.ToString(), docA.RootElement.GetProperty("scanId").GetString());
        Assert.Equal(snapB.ScanId.ToString(), docB.RootElement.GetProperty("scanId").GetString());
    }

    [Fact]
    public async Task LargeExport_DoesNotRequireFullSerializedString()
    {
        // Build a snapshot with 5,000 decisions and stream both JSON and CSV asynchronously
        var scope = ScanCoordinator.CreateScopeFromGameRoot(_gameRoot);
        var decisions = Enumerable.Range(0, 5000)
            .Select(i => new ReferenceDecision(
                $"card_{i % 100:D3}.png",
                new ResourceReference($"com.large.mod{i % 200:D3}", $"com.large.mod{i % 200:D3}", 240, i % 50, i, "ChaFileBody.skinId", i),
                ReferenceOutcome.Resolved,
                IsProvisional: false,
                EvidenceProviderPaths: [$"mod_{i % 200:D3}.zipmod"],
                DiagnosticCodes: [],
                Explanation: "Verified match"))
            .ToArray();

        var largeSnapshot = new ScanSnapshot(
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            scope,
            ScanCompletionState.Completed,
            new FileCounts(200, 200, 0, 0),
            new FileCounts(100, 100, 0, 0),
            [],
            [],
            [.. decisions],
            [],
            []);

        var jsonPath = Path.Combine(_exportDir, "large.json");
        var csvPath = Path.Combine(_exportDir, "large.csv");

        await SnapshotExporter.ExportJsonAsync(largeSnapshot, jsonPath);
        await SnapshotExporter.ExportCsvAsync(largeSnapshot, csvPath);

        Assert.True(new FileInfo(jsonPath).Length > 100_000);
        Assert.Equal(5001, (await File.ReadAllLinesAsync(csvPath)).Length);
        Assert.Empty(Directory.GetFiles(_exportDir, "*.tmp"));
    }

    private async Task<ScanSnapshot> CreateSampleSnapshotAsync()
    {
        var modPath = Path.Combine(_gameRoot, "mods", "sample.zipmod");
        if (!File.Exists(modPath))
        {
            File.WriteAllBytes(
                modPath,
                SyntheticZipmodBuilder.BuildZip(
                    ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.sample.mod</guid></manifest>"),
                    ("abdata/list/characustom/00/items.csv", "240\n0\npath\nID,Name\n1,Item1\n")));
        }

        var cardPath = Path.Combine(_gameRoot, "UserData", "chara", "sample.png");
        if (!File.Exists(cardPath))
        {
            var card = SyntheticCardBuilder.BuildHs2Card(
                [
                    ("Parameter2", "0.0.0", [1]),
                    ("KKEx", "3", SyntheticCardBuilder.EncodeKkexWithUar([SyntheticCardBuilder.EncodeResolveInfo("com.sample.mod", 240, 1)]))
                ]);
            File.WriteAllBytes(cardPath, card);
        }

        return await ScanCoordinator.RunAsync(ScanCoordinator.CreateScopeFromGameRoot(_gameRoot));
    }
}
