using System.Collections.Immutable;
using System.Text.Json;
using ZipModLens.Core.Domain;
using ZipModLens.Core.Export;
using ZipModLens.Core.Scanning;
using ZipModLens.Core.Tests.Fixtures;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class ExportPrivacyTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _gameRoot;
    private readonly string _exportDir;

    public ExportPrivacyTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ZipModLens_FIX07_" + Guid.NewGuid().ToString("N"));
        _gameRoot = Path.Combine(_tempRoot, "SecretUserInstall", "HS2");
        _exportDir = Path.Combine(_tempRoot, "Exports");
        Directory.CreateDirectory(Path.Combine(_gameRoot, "mods", "MyMods"));
        Directory.CreateDirectory(Path.Combine(_gameRoot, "UserData", "chara", "female"));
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
    public async Task DefaultJsonExport_DoesNotExposeAbsolutePaths()
    {
        var snapshot = await CreateScanSnapshotAsync();
        var jsonPath = Path.Combine(_exportDir, "default.json");

        await SnapshotExporter.ExportJsonAsync(snapshot, jsonPath);
        var jsonText = await File.ReadAllTextAsync(jsonPath);

        Assert.DoesNotContain("SecretUserInstall", jsonText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_gameRoot, jsonText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(snapshot.Scope.ModsRoot, jsonText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(snapshot.Scope.CardsRoot, jsonText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"fullPath\"", jsonText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DefaultCsvExport_DoesNotExposeAbsolutePaths()
    {
        var snapshot = await CreateScanSnapshotAsync();
        var csvPath = Path.Combine(_exportDir, "default.csv");

        await SnapshotExporter.ExportCsvAsync(snapshot, csvPath);
        var csvText = await File.ReadAllTextAsync(csvPath);

        Assert.DoesNotContain("SecretUserInstall", csvText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_gameRoot, csvText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MyMods/example.zipmod", csvText, StringComparison.Ordinal);
        Assert.Contains("female/example.png", csvText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NestedDiagnostics_DoNotExposeAbsolutePaths()
    {
        var scope = ScanCoordinator.CreateScopeFromGameRoot(_gameRoot);
        var absModPath = Path.Combine(scope.ModsRoot, "MyMods", "broken.zipmod");
        var snapshot = new ScanSnapshot(
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            scope,
            ScanCompletionState.Partial,
            new FileCounts(1, 0, 0, 1),
            new FileCounts(0, 0, 0, 0),
            [
                new FileResult<ModProvider>(
                    "MyMods/broken.zipmod",
                    absModPath,
                    FileResultStatus.Failed,
                    null,
                    [
                        new Diagnostic(
                            DiagnosticCode.AccessDenied,
                            DiagnosticSeverity.Error,
                            absModPath,
                            DiagnosticStage.Archive,
                            $"Access to the path '{absModPath}' is denied.")
                    ])
            ],
            [],
            [],
            [],
            [
                new Diagnostic(
                    DiagnosticCode.IoError,
                    DiagnosticSeverity.Error,
                    scope.CardsRoot,
                    DiagnosticStage.Discovery,
                    $"Directory does not exist: '{scope.CardsRoot}'.")
            ]);

        var jsonPath = Path.Combine(_exportDir, "nested_diags.json");
        await SnapshotExporter.ExportJsonAsync(snapshot, jsonPath);
        var jsonText = await File.ReadAllTextAsync(jsonPath);

        Assert.DoesNotContain("SecretUserInstall", jsonText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_gameRoot, jsonText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MyMods/broken.zipmod", jsonText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_PreservesRelativeProviderEvidence()
    {
        var snapshot = await CreateScanSnapshotAsync();
        var jsonPath = Path.Combine(_exportDir, "evidence.json");

        await SnapshotExporter.ExportJsonAsync(snapshot, jsonPath);
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(jsonPath));

        var decision = doc.RootElement.GetProperty("decisions")[0];
        Assert.Equal("female/example.png", decision.GetProperty("cardRelativePath").GetString());
        Assert.Equal("MyMods/example.zipmod", decision.GetProperty("evidenceProviderPaths")[0].GetString());
    }

    [Fact]
    public async Task Export_PreservesOriginalModIdentifiers()
    {
        // A GUID containing slashes or path-like segments must NEVER be altered by path redaction
        const string pathLikeGuid = "author/pack/custom.item.v1";
        var mod = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", $"<manifest schema-ver=\"1\"><guid>{pathLikeGuid}</guid><name>PathLike</name></manifest>"),
            ("abdata/list/characustom/00/items.csv", "240\n0\npath\nID,Name\n1,Item1\n"));
        File.WriteAllBytes(Path.Combine(_gameRoot, "mods", "MyMods", "pathlike.zipmod"), mod);

        var card = SyntheticCardBuilder.BuildHs2Card(
            [
                ("Parameter2", "0.0.0", [1]),
                ("KKEx", "3", SyntheticCardBuilder.EncodeKkexWithUar([SyntheticCardBuilder.EncodeResolveInfo(pathLikeGuid, 240, 1)]))
            ]);
        File.WriteAllBytes(Path.Combine(_gameRoot, "UserData", "chara", "female", "pathlike.png"), card);

        var snapshot = await ScanCoordinator.RunAsync(ScanCoordinator.CreateScopeFromGameRoot(_gameRoot));
        var jsonPath = Path.Combine(_exportDir, "ids.json");
        await SnapshotExporter.ExportJsonAsync(snapshot, jsonPath);

        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(jsonPath));
        var decision = doc.RootElement.GetProperty("decisions")[0];
        Assert.Equal(pathLikeGuid, decision.GetProperty("reference").GetProperty("rawModId").GetString());
        Assert.Equal(pathLikeGuid, decision.GetProperty("reference").GetProperty("normalizedModId").GetString());
    }

    [Fact]
    public async Task ExportSchema_IsIndependentOfInternalDomainModels()
    {
        var snapshot = await CreateScanSnapshotAsync();
        var dto = SnapshotExporter.BuildJsonPayload(snapshot);

        Assert.IsType<JsonExportDocument>(dto);
        Assert.IsType<ExportScopeDto>(dto.Scope);
        Assert.All(dto.ModFiles, static m => Assert.IsType<ExportModFileDto>(m));
        Assert.All(dto.CardFiles, static c => Assert.IsType<ExportCardFileDto>(c));
        Assert.All(dto.Decisions, static d => Assert.IsType<ExportReferenceDecisionDto>(d));
        Assert.All(dto.ReverseIndex, static r => Assert.IsType<ExportReverseLookupDto>(r));
        Assert.Null(dto.Scope.GameRoot);
        Assert.Equal("<mods>", dto.Scope.ModsRoot);
        Assert.Equal("<cards>", dto.Scope.CardsRoot);
    }

    private async Task<ScanSnapshot> CreateScanSnapshotAsync()
    {
        var mod = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.privacy.mod</guid><name>PrivacyMod</name></manifest>"),
            ("abdata/list/characustom/00/items.csv", "240\n0\npath\nID,Name\n1,Item1\n"));
        File.WriteAllBytes(Path.Combine(_gameRoot, "mods", "MyMods", "example.zipmod"), mod);

        var card = SyntheticCardBuilder.BuildHs2Card(
            [
                ("Parameter2", "0.0.0", [1]),
                ("KKEx", "3", SyntheticCardBuilder.EncodeKkexWithUar([SyntheticCardBuilder.EncodeResolveInfo("com.privacy.mod", 240, 1)]))
            ]);
        File.WriteAllBytes(Path.Combine(_gameRoot, "UserData", "chara", "female", "example.png"), card);

        return await ScanCoordinator.RunAsync(ScanCoordinator.CreateScopeFromGameRoot(_gameRoot));
    }
}
