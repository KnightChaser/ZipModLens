using System.Collections.Immutable;
using ZipModLens.Core.Domain;
using ZipModLens.Core.Resolution;
using ZipModLens.Core.Scanning;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class DependencyResolverTests
{
    [Fact]
    public void ResolveSingle_PogSkinOracle_ResolvedThenMissingResourceThenIndeterminate()
    {
        var ref231 = new ResourceReference("com.hooh.pogskin", "com.hooh.pogskin", 231, 0, 100001641, "ChaFileBody.skinId", 0);
        var ref232 = new ResourceReference("com.hooh.pogskin", "com.hooh.pogskin", 232, 0, 100001638, "ChaFileBody.detailId", 1);

        // 1. Both zero-slot categories present -> Resolved
        var fullProvider = MakeProvider(
            "mods/pogskin.zipmod",
            "com.hooh.pogskin",
            keys: [new(231, 0), new(232, 0)],
            coverage: new ListCoverage(CategoryCoverageState.Complete, ImmutableDictionary<int, CategoryCoverageState>.Empty));

        var fullInv = MakeInventory([fullProvider], isComplete: true);
        var d231 = DependencyResolver.ResolveSingle(fullInv, "chara/card.png", ref231);
        var d232 = DependencyResolver.ResolveSingle(fullInv, "chara/card.png", ref232);
        Assert.Equal(ReferenceOutcome.Resolved, d231.Outcome);
        Assert.False(d231.IsProvisional);
        Assert.Equal(ReferenceOutcome.Resolved, d232.Outcome);

        // 2. Remove category 232 under complete coverage -> MissingResource
        var missingCatProvider = MakeProvider(
            "mods/pogskin.zipmod",
            "com.hooh.pogskin",
            keys: [new(231, 0)],
            coverage: new ListCoverage(CategoryCoverageState.Complete, ImmutableDictionary<int, CategoryCoverageState>.Empty));

        var missingCatInv = MakeInventory([missingCatProvider], isComplete: true);
        var missingRes = DependencyResolver.ResolveSingle(missingCatInv, "chara/card.png", ref232);
        Assert.Equal(ReferenceOutcome.MissingResource, missingRes.Outcome);

        // 3. Same missing category 232 under incomplete coverage -> Indeterminate
        var incompleteCovProvider = MakeProvider(
            "mods/pogskin.zipmod",
            "com.hooh.pogskin",
            keys: [new(231, 0)],
            coverage: new ListCoverage(
                CategoryCoverageState.Incomplete,
                ImmutableDictionary<int, CategoryCoverageState>.Empty.Add(231, CategoryCoverageState.Complete)));

        var incompleteCovInv = MakeInventory([incompleteCovProvider], isComplete: true);
        var indet = DependencyResolver.ResolveSingle(incompleteCovInv, "chara/card.png", ref232);
        Assert.Equal(ReferenceOutcome.Indeterminate, indet.Outcome);
        Assert.Contains(DiagnosticCode.IncompleteListCoverage, indet.DiagnosticCodes);
    }

    [Fact]
    public void ResolveSingle_PartialScan_LabelsMatchProvisionalAndTurnsAbsentModIntoIndeterminate()
    {
        var provider = MakeProvider("mods/ok.zipmod", "com.ok.mod", keys: [new(240, 1)]);
        var partialInv = MakeInventory([provider], isComplete: false);

        var matched = DependencyResolver.ResolveSingle(
            partialInv,
            "chara/c.png",
            new ResourceReference("com.ok.mod", "com.ok.mod", 240, 1, null, null, 0));

        Assert.Equal(ReferenceOutcome.Resolved, matched.Outcome);
        Assert.True(matched.IsProvisional);
        Assert.Contains(DiagnosticCode.IncompleteScan, matched.DiagnosticCodes);

        var absent = DependencyResolver.ResolveSingle(
            partialInv,
            "chara/c.png",
            new ResourceReference("com.missing.mod", "com.missing.mod", 240, 1, null, null, 1));

        Assert.Equal(ReferenceOutcome.Indeterminate, absent.Outcome);
        Assert.Contains(DiagnosticCode.IncompleteScan, absent.DiagnosticCodes);
    }

    [Fact]
    public void ResolveSingle_DuplicateEligibleProviders_ReturnsIndeterminateWithDuplicateGuid()
    {
        var p1 = MakeProvider("mods/a.zipmod", "com.dup.mod", keys: [new(240, 1)], isDuplicate: true);
        var p2 = MakeProvider("mods/b.zipmod", "com.dup.mod", keys: [new(240, 1)], isDuplicate: true);
        var inv = MakeInventory([p1, p2], isComplete: true);

        var decision = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.dup.mod", "com.dup.mod", 240, 1, null, null, 0));

        Assert.Equal(ReferenceOutcome.Indeterminate, decision.Outcome);
        Assert.Contains(DiagnosticCode.DuplicateGuid, decision.DiagnosticCodes);
        Assert.Equal<string>(["mods/a.zipmod", "mods/b.zipmod"], decision.EvidenceProviderPaths);
    }

    [Fact]
    public void ResolveSingle_OnlyIncompatibleProvider_ReturnsIncompatibleGame()
    {
        var kkProvider = MakeProvider(
            "mods/kk.zipmod",
            "com.kk.only",
            compatibility: GameCompatibilityStatus.IncompatibleGame);
        var inv = MakeInventory([kkProvider], isComplete: true);

        var decision = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.kk.only", "com.kk.only", 240, 1, null, null, 0));

        Assert.Equal(ReferenceOutcome.IncompatibleGame, decision.Outcome);
        Assert.Contains(DiagnosticCode.IncompatibleGame, decision.DiagnosticCodes);
        Assert.Single(decision.EvidenceProviderPaths, "mods/kk.zipmod");
    }

    [Fact]
    public void ResolveSingle_ApplicableMigrationHint_ReturnsMigrationCandidate()
    {
        var migratedProvider = MakeProvider(
            "mods/new.zipmod",
            "com.new.mod",
            migrations:
            [
                new MigrationHint(MigrationType.Migrate, "com.old.mod", "com.new.mod", "247", 247, 109, 200)
            ]);
        var inv = MakeInventory([migratedProvider], isComplete: true);

        var decision = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.old.mod", "com.old.mod", 247, 109, null, null, 0));

        Assert.Equal(ReferenceOutcome.MigrationCandidate, decision.Outcome);
        Assert.Single(decision.EvidenceProviderPaths, "mods/new.zipmod");
    }

    [Fact]
    public void ResolveSingle_CaseMismatchGuid_ReturnsMissingModUnderCompleteScan()
    {
        var provider = MakeProvider("mods/example.zipmod", "com.Example.Mod", keys: [new(240, 1)]);
        var inv = MakeInventory([provider], isComplete: true);

        var decision = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.example.mod", "com.example.mod", 240, 1, null, null, 0));

        Assert.Equal(ReferenceOutcome.MissingMod, decision.Outcome);
    }

    [Fact]
    public void ResolveSingle_ExactMatchTakesPrecedenceOverMigration()
    {
        var provider = MakeProvider(
            "mods/mod.zipmod",
            "com.example.mod",
            keys: [new(240, 10), new(240, 20)],
            migrations:
            [
                new MigrationHint(MigrationType.Migrate, "com.example.mod", "com.example.mod", "240", 240, 10, 20)
            ]);
        var inv = MakeInventory([provider], isComplete: true);

        var decision = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.example.mod", "com.example.mod", 240, 10, null, null, 0));

        Assert.Equal(ReferenceOutcome.Resolved, decision.Outcome);
        Assert.False(decision.IsProvisional);
        Assert.Single(decision.EvidenceProviderPaths, "mods/mod.zipmod");
    }

    [Fact]
    public void ResolveSingle_SameGuidSlotMigration_ReturnsMigrationCandidate()
    {
        var provider = MakeProvider(
            "mods/mod_v2.zipmod",
            "com.example.mod",
            keys: [new(240, 20)],
            coverage: ListCoverage.CompleteEmpty,
            migrations:
            [
                new MigrationHint(MigrationType.Migrate, "com.example.mod", "com.example.mod", "240", 240, 10, 20)
            ]);
        var inv = MakeInventory([provider], isComplete: true);

        var decision = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.example.mod", "com.example.mod", 240, 10, null, null, 0));

        Assert.Equal(ReferenceOutcome.MigrationCandidate, decision.Outcome);
        Assert.False(decision.IsProvisional);
        Assert.Single(decision.EvidenceProviderPaths, "mods/mod_v2.zipmod");
        Assert.Empty(decision.DiagnosticCodes);
    }

    [Fact]
    public void ResolveSingle_MissingGuidWithMigration_ReturnsMigrationCandidate()
    {
        var provider = MakeProvider(
            "mods/new.zipmod",
            "com.new.mod",
            keys: [new(247, 200)],
            migrations:
            [
                new MigrationHint(MigrationType.MigrateAll, "com.old.mod", "com.new.mod", null, null, null, null)
            ]);
        var inv = MakeInventory([provider], isComplete: true);

        var decision = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.old.mod", "com.old.mod", 247, 109, null, null, 0));

        Assert.Equal(ReferenceOutcome.MigrationCandidate, decision.Outcome);
        Assert.Single(decision.EvidenceProviderPaths, "mods/new.zipmod");
    }

    [Fact]
    public void ResolveSingle_UnrelatedSlotMigration_DoesNotMatch()
    {
        var provider = MakeProvider(
            "mods/mod.zipmod",
            "com.example.mod",
            keys: [new(240, 20)],
            coverage: ListCoverage.CompleteEmpty,
            migrations:
            [
                new MigrationHint(MigrationType.Migrate, "com.example.mod", "com.example.mod", "240", 240, 10, 20),
                new MigrationHint(MigrationType.Migrate, "com.example.mod", "com.example.mod", "bo_top", null, 11, 21)
            ]);
        var inv = MakeInventory([provider], isComplete: true);

        var decision = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.example.mod", "com.example.mod", 240, 99, null, null, 0));

        Assert.Equal(ReferenceOutcome.MissingResource, decision.Outcome);
    }

    [Fact]
    public void ResolveSingle_UnrelatedCategoryMigration_DoesNotMatch()
    {
        var provider = MakeProvider(
            "mods/mod.zipmod",
            "com.example.mod",
            keys: [new(240, 20)],
            coverage: ListCoverage.CompleteEmpty,
            migrations:
            [
                new MigrationHint(MigrationType.Migrate, "com.example.mod", "com.example.mod", "247", 247, 10, 20)
            ]);
        var inv = MakeInventory([provider], isComplete: true);

        var decision = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.example.mod", "com.example.mod", 240, 10, null, null, 0));

        Assert.Equal(ReferenceOutcome.MissingResource, decision.Outcome);
    }

    [Fact]
    public void ResolveSingle_NoMigrationWithCompleteCoverage_ReturnsMissingResource()
    {
        var provider = MakeProvider(
            "mods/mod.zipmod",
            "com.example.mod",
            keys: [new(240, 1)],
            coverage: ListCoverage.CompleteEmpty);
        var inv = MakeInventory([provider], isComplete: true);

        var decision = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.example.mod", "com.example.mod", 240, 2, null, null, 0));

        Assert.Equal(ReferenceOutcome.MissingResource, decision.Outcome);
        Assert.False(decision.IsProvisional);
    }

    [Fact]
    public void ResolveSingle_IncompleteCoverage_DoesNotAssertMissingResource()
    {
        var provider = MakeProvider(
            "mods/mod.zipmod",
            "com.example.mod",
            keys: [new(240, 1)],
            coverage: new ListCoverage(CategoryCoverageState.Incomplete, ImmutableDictionary<int, CategoryCoverageState>.Empty));
        var inv = MakeInventory([provider], isComplete: true);

        var decision = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.example.mod", "com.example.mod", 240, 2, null, null, 0));

        Assert.Equal(ReferenceOutcome.Indeterminate, decision.Outcome);
        Assert.Contains(DiagnosticCode.IncompleteListCoverage, decision.DiagnosticCodes);
    }

    [Fact]
    public void ResolveSingle_AmbiguousMigration_PreservesDiagnosticEvidence()
    {
        var p1 = MakeProvider(
            "mods/new_a.zipmod",
            "com.new.a",
            migrations:
            [
                new MigrationHint(MigrationType.Migrate, "com.old.mod", "com.new.a", "240", 240, 10, 20)
            ]);
        var p2 = MakeProvider(
            "mods/new_b.zipmod",
            "com.new.b",
            migrations:
            [
                new MigrationHint(MigrationType.Migrate, "com.old.mod", "com.new.b", "240", 240, 10, 30)
            ]);
        var inv = MakeInventory([p1, p2], isComplete: true);

        var decision = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.old.mod", "com.old.mod", 240, 10, null, null, 0));

        Assert.Equal(ReferenceOutcome.MigrationCandidate, decision.Outcome);
        Assert.Equal<string>(["mods/new_a.zipmod", "mods/new_b.zipmod"], decision.EvidenceProviderPaths);
        Assert.Contains("ambiguous", decision.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResolveSingle_StripAllMigration_DistinguishesStrippingFromReplacement()
    {
        var provider = MakeProvider(
            "mods/stripper.zipmod",
            "com.stripper.mod",
            migrations:
            [
                new MigrationHint(MigrationType.StripAll, "com.deprecated.mod", null, null, null, null, null)
            ]);
        var inv = MakeInventory([provider], isComplete: true);

        var decision = DependencyResolver.ResolveSingle(
            inv,
            "chara/c.png",
            new ResourceReference("com.deprecated.mod", "com.deprecated.mod", 240, 1, null, null, 0));

        Assert.Equal(ReferenceOutcome.MigrationCandidate, decision.Outcome);
        Assert.Contains("StripAll", decision.Explanation, StringComparison.Ordinal);
        Assert.Single(decision.EvidenceProviderPaths, "mods/stripper.zipmod");
    }

    private static ModProvider MakeProvider(
        string relativePath,
        string guid,
        IEnumerable<ResourceKey>? keys = null,
        ListCoverage? coverage = null,
        GameCompatibilityStatus compatibility = GameCompatibilityStatus.Universal,
        IEnumerable<MigrationHint>? migrations = null,
        bool isDuplicate = false)
    {
        var manifest = new ModManifest(
            SchemaVersion: 1,
            RawGuid: guid,
            NormalizedGuid: guid,
            Name: guid,
            Version: "1.0",
            Author: null,
            Website: null,
            Description: null,
            DeclaredGames: compatibility == GameCompatibilityStatus.IncompatibleGame ? ["Koikatsu"] : [],
            MigrationHints: migrations is null ? [] : [.. migrations]);

        return new ModProvider(
            RelativePath: relativePath,
            FullPath: relativePath,
            Manifest: manifest,
            Compatibility: compatibility,
            ResourceKeys: keys is null ? [] : [.. keys],
            Coverage: coverage ?? ListCoverage.CompleteEmpty,
            IsDuplicateGuid: isDuplicate);
    }

    private static ModInventory MakeInventory(IEnumerable<ModProvider> providers, bool isComplete)
    {
        var files = providers
            .Select(static p => new FileResult<ModProvider>(p.RelativePath, p.FullPath, FileResultStatus.Succeeded, p, []))
            .ToImmutableArray();

        return new ModInventory(
            files,
            new FileCounts(files.Length, files.Length, 0, 0),
            isComplete,
            []);
    }
}
