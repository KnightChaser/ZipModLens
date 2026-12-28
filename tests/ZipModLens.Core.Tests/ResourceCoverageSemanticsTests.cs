using System.Text.Json;
using ZipModLens.Core.Domain;
using ZipModLens.Core.Export;
using ZipModLens.Core.Resolution;
using ZipModLens.Core.Scanning;
using ZipModLens.Core.Tests.Fixtures;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class ResourceCoverageSemanticsTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _gameRoot;
    private readonly string _exportDir;

    public ResourceCoverageSemanticsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ZipModLens_FIX08_" + Guid.NewGuid().ToString("N"));
        _gameRoot = Path.Combine(_tempRoot, "HS2");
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
    public void ValidManifestWithMalformedCsv_PreservesProviderIdentity()
    {
        var mod = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.partial.csv</guid><name>PartialCsv</name></manifest>"),
            ("abdata/list/characustom/00/broken.csv", "240\n0\npath\nID,Name\n1,ValidRow\nnot_a_number,BrokenRow\n"));

        File.WriteAllBytes(Path.Combine(_gameRoot, "mods", "partial.zipmod"), mod);

        var inv = ModScanner.ScanDirectory(Path.Combine(_gameRoot, "mods"));

        Assert.True(inv.IsProviderDiscoveryComplete);
        Assert.False(inv.IsResourceCoverageComplete);
        Assert.Equal(1, inv.IncompleteResourceCoverageArchiveCount);
        Assert.Equal(1, inv.Counts.Succeeded);
        Assert.Equal(0, inv.Counts.Failed);

        var provider = Assert.Single(inv.GetProviders("com.partial.csv"));
        Assert.Equal("PartialCsv", provider.Manifest.Name);
        Assert.Contains(new ResourceKey(240, 1), provider.ResourceKeys);
        Assert.Equal(CategoryCoverageState.Incomplete, provider.Coverage.OverallState);
        Assert.False(provider.Coverage.IsCategoryComplete(240));
    }

    [Fact]
    public void MalformedCsv_DoesNotProduceFalseMissingResource()
    {
        var mod = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.partial.csv</guid></manifest>"),
            ("abdata/list/characustom/00/broken.csv", "240\n0\npath\nID,Name\n1,ValidRow\nbad_id,BrokenRow\n"));

        File.WriteAllBytes(Path.Combine(_gameRoot, "mods", "partial.zipmod"), mod);

        var inv = ModScanner.ScanDirectory(Path.Combine(_gameRoot, "mods"));

        // Missing slot in incomplete category -> Indeterminate (NOT MissingResource)
        var missingInBadCat = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.partial.csv", "com.partial.csv", 240, 99, null, null, 0));
        Assert.Equal(ReferenceOutcome.Indeterminate, missingInBadCat.Outcome);
        Assert.Contains(DiagnosticCode.IncompleteListCoverage, missingInBadCat.DiagnosticCodes);

        // Positive match in the same archive still resolves
        var presentInBadCat = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.partial.csv", "com.partial.csv", 240, 1, null, null, 1));
        Assert.Equal(ReferenceOutcome.Resolved, presentInBadCat.Outcome);

        // Unrelated missing GUID still resolves as MissingMod because ProviderDiscovery is complete
        var unrelatedMissing = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.unrelated.absent", "com.unrelated.absent", 240, 1, null, null, 2));
        Assert.Equal(ReferenceOutcome.MissingMod, unrelatedMissing.Outcome);
    }

    [Fact]
    public void IncompleteCategory_DoesNotInvalidateVerifiedOtherCategory()
    {
        var mod = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.mixed.cats</guid></manifest>"),
            ("abdata/list/characustom/00/good_240.csv", "240\n0\npath\nID,Name\n1,Top1\n"),
            ("abdata/list/characustom/00/bad_247.csv", "247\n0\npath\nID,Name\n1,Shoe1\nbad,Broken\n"));

        File.WriteAllBytes(Path.Combine(_gameRoot, "mods", "mixed.zipmod"), mod);

        var inv = ModScanner.ScanDirectory(Path.Combine(_gameRoot, "mods"));
        var provider = Assert.Single(inv.GetProviders("com.mixed.cats"));

        Assert.False(provider.Coverage.HasUnknownCategoryFailure);
        Assert.True(provider.Coverage.IsCategoryComplete(240));
        Assert.False(provider.Coverage.IsCategoryComplete(247));

        // Category 240 is verified complete -> missing slot 99 is MissingResource
        var cat240Missing = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.mixed.cats", "com.mixed.cats", 240, 99, null, null, 0));
        Assert.Equal(ReferenceOutcome.MissingResource, cat240Missing.Outcome);

        // Category 247 is incomplete -> missing slot 99 is Indeterminate
        var cat247Missing = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.mixed.cats", "com.mixed.cats", 247, 99, null, null, 1));
        Assert.Equal(ReferenceOutcome.Indeterminate, cat247Missing.Outcome);
    }

    [Fact]
    public void UnknownCategoryCsvFailure_InvalidatesAllCategoriesConservatively()
    {
        var mod = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.unknown.catfail</guid></manifest>"),
            ("abdata/list/characustom/00/good_240.csv", "240\n0\npath\nID,Name\n1,Top1\n"),
            ("abdata/list/characustom/00/unreadable_header.csv", "not_a_category\n0\npath\nID,Name\n2,Unknown\n"));

        File.WriteAllBytes(Path.Combine(_gameRoot, "mods", "unknown_cat.zipmod"), mod);

        var inv = ModScanner.ScanDirectory(Path.Combine(_gameRoot, "mods"));
        var provider = Assert.Single(inv.GetProviders("com.unknown.catfail"));

        Assert.True(provider.Coverage.HasUnknownCategoryFailure);
        Assert.False(provider.Coverage.IsCategoryComplete(240));

        // Even category 240 cannot assert MissingResource because the unreadable CSV may have belonged to category 240
        var cat240Missing = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.unknown.catfail", "com.unknown.catfail", 240, 99, null, null, 0));
        Assert.Equal(ReferenceOutcome.Indeterminate, cat240Missing.Outcome);
    }

    [Fact]
    public void NoApplicableCsv_IsDistinguishedFromFailedCsv()
    {
        var zeroCsvMod = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.no.csv</guid></manifest>"),
            ("abdata/studio/info/studio.csv", "ignored studio csv"));
        var failedCsvMod = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.failed.csv</guid></manifest>"),
            ("abdata/list/characustom/00/short.csv", "240\nonly_two_lines\n"));

        File.WriteAllBytes(Path.Combine(_gameRoot, "mods", "zero_csv.zipmod"), zeroCsvMod);
        File.WriteAllBytes(Path.Combine(_gameRoot, "mods", "failed_csv.zipmod"), failedCsvMod);

        var inv = ModScanner.ScanDirectory(Path.Combine(_gameRoot, "mods"));

        var zeroProvider = Assert.Single(inv.GetProviders("com.no.csv"));
        Assert.Equal(CategoryCoverageState.Complete, zeroProvider.Coverage.OverallState);
        Assert.Equal(0, zeroProvider.Coverage.ApplicableCsvCount);
        Assert.Equal(0, zeroProvider.Coverage.FailedCsvCount);

        var failedProvider = Assert.Single(inv.GetProviders("com.failed.csv"));
        Assert.Equal(CategoryCoverageState.Incomplete, failedProvider.Coverage.OverallState);
        Assert.Equal(1, failedProvider.Coverage.ApplicableCsvCount);
        Assert.Equal(1, failedProvider.Coverage.FailedCsvCount);
    }

    [Fact]
    public async Task FailedManifest_MarksProviderDiscoveryIncomplete()
    {
        var badManifest = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><name>MissingGuid</name></manifest>"));
        File.WriteAllBytes(Path.Combine(_gameRoot, "mods", "bad_manifest.zipmod"), badManifest);

        var snapshot = await ScanCoordinator.RunAsync(ScanCoordinator.CreateScopeFromGameRoot(_gameRoot));

        Assert.Equal(ScanCompletionState.Partial, snapshot.CompletionState);
        Assert.NotNull(snapshot.Completeness);
        Assert.False(snapshot.Completeness!.IsProviderDiscoveryComplete);
        Assert.False(snapshot.Completeness.IsResourceCoverageComplete);
        Assert.True(snapshot.Completeness.IsCardDiscoveryComplete);
    }

    [Fact]
    public async Task IncompleteResourceCoverage_IsVisibleInSnapshot()
    {
        var mod = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.partial.csv</guid></manifest>"),
            ("abdata/list/characustom/00/broken.csv", "240\n0\npath\nID,Name\nbad_id,Broken\n"));
        File.WriteAllBytes(Path.Combine(_gameRoot, "mods", "partial.zipmod"), mod);

        var snapshot = await ScanCoordinator.RunAsync(ScanCoordinator.CreateScopeFromGameRoot(_gameRoot));

        Assert.Equal(ScanCompletionState.Partial, snapshot.CompletionState);
        Assert.NotNull(snapshot.Completeness);
        Assert.True(snapshot.Completeness!.IsProviderDiscoveryComplete);
        Assert.False(snapshot.Completeness.IsResourceCoverageComplete);
        Assert.True(snapshot.Completeness.IsCardDiscoveryComplete);
        Assert.Equal(1, snapshot.Completeness.IncompleteResourceCoverageArchiveCount);
    }

    [Fact]
    public async Task IncompleteResourceCoverage_IsVisibleInExport()
    {
        var mod = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.partial.csv</guid></manifest>"),
            ("abdata/list/characustom/00/broken.csv", "240\n0\npath\nID,Name\nbad_id,Broken\n"));
        File.WriteAllBytes(Path.Combine(_gameRoot, "mods", "partial.zipmod"), mod);

        var snapshot = await ScanCoordinator.RunAsync(ScanCoordinator.CreateScopeFromGameRoot(_gameRoot));

        var jsonPath = Path.Combine(_exportDir, "coverage.json");
        var csvPath = Path.Combine(_exportDir, "coverage.csv");
        SnapshotExporter.ExportJson(snapshot, jsonPath);
        SnapshotExporter.ExportCsv(snapshot, csvPath);

        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        Assert.Equal("Partial", doc.RootElement.GetProperty("completionState").GetString());
        var completeness = doc.RootElement.GetProperty("completeness");
        Assert.True(completeness.GetProperty("isProviderDiscoveryComplete").GetBoolean());
        Assert.False(completeness.GetProperty("isResourceCoverageComplete").GetBoolean());
        Assert.Equal(1, completeness.GetProperty("incompleteResourceCoverageArchiveCount").GetInt32());

        var csvLines = File.ReadAllLines(csvPath);
        Assert.Contains(csvLines, static l => l.Contains("\"ModIncompleteCoverage\"", StringComparison.Ordinal) && l.Contains("IncompleteListCoverage", StringComparison.Ordinal));
    }
}
