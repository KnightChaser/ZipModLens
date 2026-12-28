using ZipModLens.Core.Domain;
using ZipModLens.Core.Scanning;
using ZipModLens.Core.Tests.Fixtures;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class ModScannerTests : IDisposable
{
    private readonly string _tempRoot;

    public ModScannerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ZipModLens_T14_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ScanDirectory_PreservesDuplicateEligibleGuidsAndIncompatibleProviders()
    {
        var modA = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.dup.mod</guid><version>1.0</version></manifest>"),
            ("abdata/list/characustom/00/top.csv", "240\n0\npath\nID,Name\n1,Top\n"));
        var modB = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.dup.mod</guid><version>2.0</version></manifest>"),
            ("abdata/list/characustom/00/top.csv", "240\n0\npath\nID,Name\n1,Top\n"));
        var kkOnly = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.kk.only</guid><game>Koikatsu</game></manifest>"));

        Directory.CreateDirectory(Path.Combine(_tempRoot, "sub"));
        File.WriteAllBytes(Path.Combine(_tempRoot, "a.zipmod"), modA);
        File.WriteAllBytes(Path.Combine(_tempRoot, "sub", "b.zipmod"), modB);
        File.WriteAllBytes(Path.Combine(_tempRoot, "kk.zipmod"), kkOnly);

        var inventory = ModScanner.ScanDirectory(_tempRoot);

        Assert.True(inventory.IsProviderDiscoveryComplete);
        Assert.Equal(3, inventory.Counts.Attempted);
        Assert.Equal(3, inventory.Counts.Succeeded);
        Assert.Equal(0, inventory.Counts.Failed);

        var dupProviders = inventory.GetProviders("com.dup.mod");
        Assert.Equal(2, dupProviders.Length);
        Assert.All(dupProviders, static p => Assert.True(p.IsDuplicateGuid));
        Assert.Contains(inventory.Files, static f => f.Diagnostics.Any(d => d.Code == DiagnosticCode.DuplicateGuid));

        var kkProviders = inventory.GetProviders("com.kk.only");
        var kk = Assert.Single(kkProviders);
        Assert.False(kk.IsEligibleForHs2);
        Assert.Equal(GameCompatibilityStatus.IncompatibleGame, kk.Compatibility);
    }

    [Fact]
    public void ScanDirectory_IsolatesBrokenArchiveAndMarksProviderDiscoveryIncomplete()
    {
        var goodMod = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.good.mod</guid></manifest>"));

        File.WriteAllBytes(Path.Combine(_tempRoot, "good.zipmod"), goodMod);
        File.WriteAllBytes(Path.Combine(_tempRoot, "broken.zipmod"), [0x01, 0x02, 0x03]);

        var inventory = ModScanner.ScanDirectory(_tempRoot);

        Assert.False(inventory.IsProviderDiscoveryComplete);
        Assert.Equal(2, inventory.Counts.Attempted);
        Assert.Equal(1, inventory.Counts.Succeeded);
        Assert.Equal(1, inventory.Counts.Failed);
        Assert.Single(inventory.GetProviders("com.good.mod"));
        Assert.Contains(inventory.Files, static f => f.Status == FileResultStatus.Failed && f.Diagnostics.Any(d => d.Code == DiagnosticCode.InvalidArchive));
    }

    [Fact]
    public void ScanDirectory_MissingRootDirectory_ReturnsIncompleteWithDiscoveryDiagnostic()
    {
        var missingPath = Path.Combine(_tempRoot, "does_not_exist");

        var inventory = ModScanner.ScanDirectory(missingPath);

        Assert.False(inventory.IsProviderDiscoveryComplete);
        Assert.Equal(0, inventory.Counts.Attempted);
        Assert.Contains(inventory.DiscoveryDiagnostics, static d => d.Code == DiagnosticCode.IoError);
    }
}
