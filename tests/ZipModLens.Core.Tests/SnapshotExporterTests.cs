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
}
