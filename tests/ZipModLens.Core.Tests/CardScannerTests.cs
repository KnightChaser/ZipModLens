using ZipModLens.Core.Domain;
using ZipModLens.Core.Scanning;
using ZipModLens.Core.Tests.Fixtures;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class CardScannerTests : IDisposable
{
    private readonly string _tempRoot;

    public CardScannerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ZipModLens_T15_" + Guid.NewGuid().ToString("N"));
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
    public void ScanDirectory_DistinguishesPresentNoUarEmptyInfoPartialAndFailedCards()
    {
        // 1. Valid card with UAR references
        var validWithUar = SyntheticCardBuilder.BuildHs2Card(
            [
                ("Parameter2", "0.0.0", [1]),
                ("KKEx", "3", SyntheticCardBuilder.EncodeKkexWithUar([SyntheticCardBuilder.EncodeResolveInfo("com.hooh.pogskin", 231, 0)]))
            ]);

        // 2. Valid card with no KKEx / NoUarData
        var noUarCard = SyntheticCardBuilder.BuildHs2Card([("Parameter2", "0.0.0", [1])]);

        // 3. Valid card with explicitly empty UAR info array
        var emptyInfoCard = SyntheticCardBuilder.BuildHs2Card(
            [
                ("Parameter2", "0.0.0", [1]),
                ("KKEx", "3", SyntheticCardBuilder.EncodeKkexWithUar([]))
            ]);

        // 4. Partial card with one valid and one malformed UAR record
        var partialCard = SyntheticCardBuilder.BuildHs2Card(
            [
                ("Parameter2", "0.0.0", [1]),
                ("KKEx", "3", SyntheticCardBuilder.EncodeKkexWithUar([
                    SyntheticCardBuilder.EncodeResolveInfo("com.good.mod", 240, 1),
                    SyntheticCardBuilder.EncodeResolveInfo("   ", 240, 2)
                ]))
            ]);

        // 5. Image-only PNG (no envelope -> Failed)
        var imageOnlyPng = SyntheticCardBuilder.BuildMinimalPng();

        File.WriteAllBytes(Path.Combine(_tempRoot, "01_valid.png"), validWithUar);
        File.WriteAllBytes(Path.Combine(_tempRoot, "02_no_uar.png"), noUarCard);
        File.WriteAllBytes(Path.Combine(_tempRoot, "03_empty_info.png"), emptyInfoCard);
        File.WriteAllBytes(Path.Combine(_tempRoot, "04_partial.png"), partialCard);
        File.WriteAllBytes(Path.Combine(_tempRoot, "05_image_only.png"), imageOnlyPng);

        var scan = CardScanner.ScanDirectory(_tempRoot);

        Assert.True(scan.IsDiscoveryComplete);
        Assert.Equal(5, scan.Counts.Attempted);
        Assert.Equal(3, scan.Counts.Succeeded);
        Assert.Equal(2, scan.Counts.Failed);

        var f1 = scan.Files.Single(static f => f.RelativePath == "01_valid.png");
        Assert.Equal(FileResultStatus.Succeeded, f1.Status);
        Assert.Equal(UarPresence.Present, f1.Value!.UarPresence);
        Assert.True(f1.Value.IsComplete);
        Assert.Single(f1.Value.References);

        var f2 = scan.Files.Single(static f => f.RelativePath == "02_no_uar.png");
        Assert.Equal(FileResultStatus.Succeeded, f2.Status);
        Assert.Equal(UarPresence.NoUarData, f2.Value!.UarPresence);
        Assert.Empty(f2.Value.References);

        var f3 = scan.Files.Single(static f => f.RelativePath == "03_empty_info.png");
        Assert.Equal(FileResultStatus.Succeeded, f3.Status);
        Assert.Equal(UarPresence.EmptyInfoArray, f3.Value!.UarPresence);
        Assert.Empty(f3.Value.References);

        var f4 = scan.Files.Single(static f => f.RelativePath == "04_partial.png");
        Assert.Equal(FileResultStatus.Failed, f4.Status);
        Assert.NotNull(f4.Value);
        Assert.False(f4.Value!.IsComplete);
        Assert.Single(f4.Value.References);
        Assert.Contains(f4.Diagnostics, static d => d.Code == DiagnosticCode.ParseError);

        var f5 = scan.Files.Single(static f => f.RelativePath == "05_image_only.png");
        Assert.Equal(FileResultStatus.Failed, f5.Status);
        Assert.Null(f5.Value);
        Assert.Contains(f5.Diagnostics, static d => d.Code == DiagnosticCode.ImageOnlyPng);
    }
}
