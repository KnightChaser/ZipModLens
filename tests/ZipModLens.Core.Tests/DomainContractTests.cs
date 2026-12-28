using System.Collections.Immutable;
using ZipModLens.Core.Domain;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class DomainContractTests
{
    [Theory]
    [InlineData("com.hooh.pogskin", "com.hooh.pogskin")]
    [InlineData("  atoz.rozaliya.cherry  ", "atoz.rozaliya.cherry")]
    [InlineData("\tLesbianon.morepatterns\r\n", "Lesbianon.morepatterns")]
    public void ModGuidRules_TryNormalize_TrimsWithoutChangingCaseOrCoercingToUuid(string raw, string expected)
    {
        var ok = ModGuidRules.TryNormalize(raw, out var normalized);

        Assert.True(ok);
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public void ModGuidRules_TryNormalize_RejectsNullEmptyAndWhitespace(string? raw)
    {
        var ok = ModGuidRules.TryNormalize(raw, out var normalized);

        Assert.False(ok);
        Assert.Null(normalized);
    }

    [Fact]
    public void ResourceIdentity_UsesCaseSensitiveOrdinalModIdAndAllowsZeroSlot()
    {
        var a = new ResourceIdentity("com.hooh.pogskin", 231, 0);
        var b = new ResourceIdentity("com.hooh.pogskin", 231, 0);
        var differentCase = new ResourceIdentity("Com.Hooh.Pogskin", 231, 0);
        var differentCategory = new ResourceIdentity("com.hooh.pogskin", 232, 0);

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, differentCase);
        Assert.NotEqual(a, differentCategory);
    }

    [Theory]
    [InlineData(new string[0], GameCompatibilityStatus.Universal)]
    [InlineData(new[] { "   " }, GameCompatibilityStatus.Universal)]
    [InlineData(new[] { "HS2" }, GameCompatibilityStatus.CompatibleHs2)]
    [InlineData(new[] { "HoneySelect2" }, GameCompatibilityStatus.CompatibleHs2)]
    [InlineData(new[] { "  Honey Select 2  " }, GameCompatibilityStatus.CompatibleHs2)]
    [InlineData(new[] { "AI Girl", "hs2" }, GameCompatibilityStatus.CompatibleHs2)]
    [InlineData(new[] { "Koikatsu" }, GameCompatibilityStatus.IncompatibleGame)]
    [InlineData(new[] { "AI Girl" }, GameCompatibilityStatus.IncompatibleGame)]
    public void ModGuidRules_EvaluateHs2Compatibility_MatchesUpstreamAliases(
        string[] declaredGames,
        GameCompatibilityStatus expected)
    {
        var status = ModGuidRules.EvaluateHs2Compatibility(declaredGames);

        Assert.Equal(expected, status);
    }

    [Fact]
    public void ListCoverage_DistinguishesUnknownFromCompleteEmptyAndIncomplete()
    {
        var unknown = ListCoverage.Unknown;
        var completeEmpty = ListCoverage.CompleteEmpty;

        Assert.Equal(CategoryCoverageState.Unknown, unknown.GetCategoryCoverage(231));
        Assert.False(unknown.IsCategoryComplete(231));

        Assert.Equal(CategoryCoverageState.Complete, completeEmpty.GetCategoryCoverage(231));
        Assert.True(completeEmpty.IsCategoryComplete(231));

        var partial = new ListCoverage(
            CategoryCoverageState.Incomplete,
            ImmutableDictionary<int, CategoryCoverageState>.Empty
                .Add(231, CategoryCoverageState.Complete)
                .Add(232, CategoryCoverageState.Incomplete));

        Assert.True(partial.IsCategoryComplete(231));
        Assert.False(partial.IsCategoryComplete(232));
        Assert.Equal(CategoryCoverageState.Incomplete, partial.GetCategoryCoverage(300));
    }

    [Fact]
    public void CardDocument_GetDistinctModIds_PreservesCaseSensitivityAndRawReferenceCount()
    {
        var refs = ImmutableArray.Create(
            new ResourceReference("com.hooh.pogskin", "com.hooh.pogskin", 231, 0, 100001641, "ChaFileBody.skinId", 0),
            new ResourceReference("com.hooh.pogskin", "com.hooh.pogskin", 232, 0, 100001638, "ChaFileBody.detailId", 1),
            new ResourceReference("Com.Hooh.Pogskin", "Com.Hooh.Pogskin", 231, 0, 100001642, "ChaFileBody.skinId", 2));

        var card = new CardDocument(
            "chara/test.png",
            @"C:\HS2\UserData\chara\test.png",
            "【AIS_Chara】",
            "1.0.0",
            CardOriginEvidence.HoneySelect2BlocksPresent,
            UarPresence.Present,
            refs,
            IsComplete: true);

        var distinct = card.GetDistinctModIds();

        Assert.Equal(3, card.References.Length);
        Assert.Equal(2, distinct.Count);
        Assert.Contains("com.hooh.pogskin", distinct);
        Assert.Contains("Com.Hooh.Pogskin", distinct);
    }

    [Fact]
    public void ModProvider_ImmutableCollections_AreIsolatedFromSourceMutation()
    {
        var sourceGames = new List<string> { "HS2" };
        var sourceKeys = new HashSet<ResourceKey> { new(231, 0) };

        var manifest = new ModManifest(
            SchemaVersion: 1,
            RawGuid: " com.hooh.pogskin ",
            NormalizedGuid: "com.hooh.pogskin",
            Name: "PogSkin",
            Version: "1.0",
            Author: "hooh",
            Website: null,
            Description: null,
            DeclaredGames: [.. sourceGames],
            MigrationHints: []);

        var provider = new ModProvider(
            "mods/pogskin.zipmod",
            @"C:\HS2\mods\pogskin.zipmod",
            manifest,
            ModGuidRules.EvaluateHs2Compatibility(manifest.DeclaredGames),
            [.. sourceKeys],
            ListCoverage.CompleteEmpty);

        sourceGames.Add("Koikatsu");
        sourceKeys.Add(new ResourceKey(232, 0));

        Assert.Single(provider.Manifest.DeclaredGames);
        Assert.Single(provider.ResourceKeys);
        Assert.True(provider.IsEligibleForHs2);
    }

    [Fact]
    public void MigrationHint_FlagsUnresolvedSymbolicCategoryOnlyForMigrateType()
    {
        var symbolicMigrate = new MigrationHint(MigrationType.Migrate, "old.mod", "new.mod", "fo_shoes", null, 10, 20);
        var numericMigrate = new MigrationHint(MigrationType.Migrate, "old.mod", "new.mod", "247", 247, 10, 20);
        var migrateAll = new MigrationHint(MigrationType.MigrateAll, "old.mod", "new.mod", null, null, null, null);

        Assert.True(symbolicMigrate.HasUnresolvedCategory);
        Assert.False(numericMigrate.HasUnresolvedCategory);
        Assert.False(migrateAll.HasUnresolvedCategory);
    }
}
