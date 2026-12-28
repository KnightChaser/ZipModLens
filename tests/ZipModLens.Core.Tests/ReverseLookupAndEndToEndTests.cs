using ZipModLens.Core.Domain;
using ZipModLens.Core.Scanning;
using ZipModLens.Core.Tests.Fixtures;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class ReverseLookupAndEndToEndTests : IDisposable
{
    private readonly string _tempRoot;

    public ReverseLookupAndEndToEndTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ZipModLens_T17_" + Guid.NewGuid().ToString("N"));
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
    public async Task ScanCoordinator_EndToEnd_ResolvesDependenciesAndBuildsAccurateReverseLookupCounts()
    {
        var modsDir = Path.Combine(_tempRoot, "mods");
        var charaDir = Path.Combine(_tempRoot, "UserData", "chara");

        // Create mods: pogskin (231/0, 232/0), kk_only (incompatible)
        var pogskinMod = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.hooh.pogskin</guid><name>PogSkin</name></manifest>"),
            ("abdata/list/characustom/00/skin.csv", "231\n0\npath\nID,Name\n0,Skin\n"),
            ("abdata/list/characustom/00/detail.csv", "232\n0\npath\nID,Name\n0,Detail\n"));

        var kkOnlyMod = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.kk.only</guid><game>Koikatsu</game></manifest>"));

        File.WriteAllBytes(Path.Combine(modsDir, "pogskin.zipmod"), pogskinMod);
        File.WriteAllBytes(Path.Combine(modsDir, "kk_only.zipmod"), kkOnlyMod);

        // Card A: 2 properties for com.hooh.pogskin + 1 for com.kk.only + 1 missing mod
        var cardA = SyntheticCardBuilder.BuildHs2Card(
            [
                ("Parameter2", "0.0.0", [1]),
                ("KKEx", "3", SyntheticCardBuilder.EncodeKkexWithUar([
                    SyntheticCardBuilder.EncodeResolveInfo("com.hooh.pogskin", 231, 0, 100001641, "ChaFileBody.skinId"),
                    SyntheticCardBuilder.EncodeResolveInfo("com.hooh.pogskin", 232, 0, 100001638, "ChaFileBody.detailId"),
                    SyntheticCardBuilder.EncodeResolveInfo("com.kk.only", 240, 1, 100001639, "outfit.ChaFileClothes.ClothesTop"),
                    SyntheticCardBuilder.EncodeResolveInfo("com.missing.mod", 314, 706, 100001640, "ChaFileFace.eyebrowId")
                ]))
            ]);

        // Card B: 1 property for com.hooh.pogskin
        var cardB = SyntheticCardBuilder.BuildHs2Card(
            [
                ("Parameter2", "0.0.0", [1]),
                ("KKEx", "3", SyntheticCardBuilder.EncodeKkexWithUar([
                    SyntheticCardBuilder.EncodeResolveInfo("com.hooh.pogskin", 231, 0, 100002001, "ChaFileBody.skinId")
                ]))
            ]);

        File.WriteAllBytes(Path.Combine(charaDir, "card_a.png"), cardA);
        File.WriteAllBytes(Path.Combine(charaDir, "card_b.png"), cardB);

        var scope = ScanCoordinator.CreateScopeFromGameRoot(_tempRoot);
        var snapshot = await ScanCoordinator.RunAsync(scope);

        Assert.Equal(ScanCompletionState.Completed, snapshot.CompletionState);
        Assert.Equal(2, snapshot.ModFileCounts.Succeeded);
        Assert.Equal(2, snapshot.CardFileCounts.Succeeded);
        Assert.Equal(5, snapshot.Decisions.Length);

        // Reverse lookup: com.hooh.pogskin -> 2 distinct cards, 3 raw references
        var pogEntry = Assert.Single(snapshot.ReverseIndex, static e => e.NormalizedModId == "com.hooh.pogskin");
        Assert.Equal(2, pogEntry.DistinctCardCount);
        Assert.Equal(3, pogEntry.TotalReferenceCount);
        Assert.All(pogEntry.References, static d => Assert.Equal(ReferenceOutcome.Resolved, d.Outcome));
        Assert.Contains(pogEntry.References, static d => d.CardRelativePath == "card_a.png" && d.Reference.Property == "ChaFileBody.skinId");
        Assert.Contains(pogEntry.References, static d => d.CardRelativePath == "card_a.png" && d.Reference.Property == "ChaFileBody.detailId");
        Assert.Contains(pogEntry.References, static d => d.CardRelativePath == "card_b.png" && d.Reference.Property == "ChaFileBody.skinId");

        // Unresolved GUIDs also appear in reverse lookup
        var kkEntry = Assert.Single(snapshot.ReverseIndex, static e => e.NormalizedModId == "com.kk.only");
        Assert.Equal(1, kkEntry.DistinctCardCount);
        Assert.Equal(1, kkEntry.TotalReferenceCount);
        Assert.Equal(ReferenceOutcome.IncompatibleGame, kkEntry.References[0].Outcome);

        var missingEntry = Assert.Single(snapshot.ReverseIndex, static e => e.NormalizedModId == "com.missing.mod");
        Assert.Equal(1, missingEntry.DistinctCardCount);
        Assert.Equal(1, missingEntry.TotalReferenceCount);
        Assert.Equal(ReferenceOutcome.MissingMod, missingEntry.References[0].Outcome);
    }
}
