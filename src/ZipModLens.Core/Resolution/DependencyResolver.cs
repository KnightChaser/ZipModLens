using System.Collections.Immutable;
using ZipModLens.Core.Domain;
using ZipModLens.Core.Scanning;

namespace ZipModLens.Core.Resolution;

/// <summary>
/// Evaluates every decoded character card UAR reference against an immutable <see cref="ModInventory"/>
/// strictly following the six SPEC decision rules.
/// </summary>
public static class DependencyResolver
{
    /// <summary>
    /// Resolves all decoded references across <paramref name="cardFiles"/> deterministically.
    /// </summary>
    public static ImmutableArray<ReferenceDecision> ResolveAll(
        ModInventory inventory,
        ImmutableArray<FileResult<CardDocument>> cardFiles,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inventory);

        var decisions = ImmutableArray.CreateBuilder<ReferenceDecision>();

        foreach (var cardFile in cardFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (cardFile.Value is null || cardFile.Value.References.Length == 0)
            {
                continue;
            }

            foreach (var reference in cardFile.Value.References)
            {
                cancellationToken.ThrowIfCancellationRequested();
                decisions.Add(ResolveSingle(inventory, cardFile.RelativePath, reference));
            }
        }

        decisions.Sort(CompareDecisions);
        return decisions.ToImmutable();
    }

    /// <summary>
    /// Resolves a single <see cref="ResourceReference"/> against <paramref name="inventory"/>.
    /// </summary>
    public static ReferenceDecision ResolveSingle(
        ModInventory inventory,
        string cardRelativePath,
        ResourceReference reference)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(cardRelativePath);
        ArgumentNullException.ThrowIfNull(reference);

        var isModScanComplete = inventory.IsProviderDiscoveryComplete;
        var providers = inventory.GetProviders(reference.NormalizedModId);

        var eligible = providers
            .Where(static p => p.IsEligibleForHs2)
            .OrderBy(static p => p.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static p => p.RelativePath, StringComparer.Ordinal)
            .ToImmutableArray();

        var incompatible = providers
            .Where(static p => !p.IsEligibleForHs2)
            .OrderBy(static p => p.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static p => p.RelativePath, StringComparer.Ordinal)
            .ToImmutableArray();

        // Rule 2: Multiple eligible providers -> DuplicateGuid -> Indeterminate.
        if (eligible.Length > 1)
        {
            var paths = eligible.Select(static p => p.RelativePath).ToImmutableArray();
            return new ReferenceDecision(
                cardRelativePath,
                reference,
                ReferenceOutcome.Indeterminate,
                IsProvisional: !isModScanComplete,
                EvidenceProviderPaths: paths,
                DiagnosticCodes: isModScanComplete
                    ? [DiagnosticCode.DuplicateGuid]
                    : [DiagnosticCode.DuplicateGuid, DiagnosticCode.IncompleteScan],
                Explanation: $"Multiple eligible HS2 providers ({eligible.Length}) declare GUID '{reference.NormalizedModId}'; static resolution is indeterminate.");
        }

        // Rule 3 & Rule 5: Unique eligible provider.
        if (eligible.Length == 1)
        {
            var provider = eligible[0];
            if (provider.ResourceKeys.Contains(reference.ResourceKey))
            {
                var provisional = !isModScanComplete;
                return new ReferenceDecision(
                    cardRelativePath,
                    reference,
                    ReferenceOutcome.Resolved,
                    IsProvisional: provisional,
                    EvidenceProviderPaths: [provider.RelativePath],
                    DiagnosticCodes: provisional ? [DiagnosticCode.IncompleteScan] : [],
                    Explanation: provisional
                        ? $"Provisional match: provider '{provider.RelativePath}' supplies ({reference.CategoryNo}, {reference.Slot}), but provider discovery is incomplete."
                        : $"Verified match: provider '{provider.RelativePath}' supplies ({reference.CategoryNo}, {reference.Slot}).");
            }

            // Check applicable migration hints before asserting MissingResource or Indeterminate
            // (handles same-GUID slot migrations and cross-mod slot migrations where the old GUID is still present).
            if (TryCreateMigrationDecision(inventory, cardRelativePath, reference, isModScanComplete, guidPresent: true) is { } migrationDecision)
            {
                return migrationDecision;
            }

            var categoryComplete = provider.Coverage.IsCategoryComplete(reference.CategoryNo);
            if (!isModScanComplete)
            {
                var codes = categoryComplete
                    ? ImmutableArray.Create(DiagnosticCode.IncompleteScan)
                    : ImmutableArray.Create(DiagnosticCode.IncompleteScan, DiagnosticCode.IncompleteListCoverage);

                return new ReferenceDecision(
                    cardRelativePath,
                    reference,
                    ReferenceOutcome.Indeterminate,
                    IsProvisional: true,
                    EvidenceProviderPaths: [provider.RelativePath],
                    DiagnosticCodes: codes,
                    Explanation: $"Provider '{provider.RelativePath}' matched GUID '{reference.NormalizedModId}', but slot ({reference.CategoryNo}, {reference.Slot}) was not found and provider discovery is incomplete.");
            }

            if (categoryComplete)
            {
                return new ReferenceDecision(
                    cardRelativePath,
                    reference,
                    ReferenceOutcome.MissingResource,
                    IsProvisional: false,
                    EvidenceProviderPaths: [provider.RelativePath],
                    DiagnosticCodes: [],
                    Explanation: $"Provider '{provider.RelativePath}' matched GUID '{reference.NormalizedModId}' with complete coverage for category {reference.CategoryNo}, but slot {reference.Slot} is absent.");
            }

            return new ReferenceDecision(
                cardRelativePath,
                reference,
                ReferenceOutcome.Indeterminate,
                IsProvisional: false,
                EvidenceProviderPaths: [provider.RelativePath],
                DiagnosticCodes: [DiagnosticCode.IncompleteListCoverage],
                Explanation: $"Provider '{provider.RelativePath}' matched GUID '{reference.NormalizedModId}', but list coverage for category {reference.CategoryNo} is incomplete.");
        }

        // Rule 2: Only incompatible providers exist.
        if (incompatible.Length > 0)
        {
            var paths = incompatible.Select(static p => p.RelativePath).ToImmutableArray();
            if (isModScanComplete)
            {
                return new ReferenceDecision(
                    cardRelativePath,
                    reference,
                    ReferenceOutcome.IncompatibleGame,
                    IsProvisional: false,
                    EvidenceProviderPaths: paths,
                    DiagnosticCodes: [DiagnosticCode.IncompatibleGame],
                    Explanation: $"Only incompatible provider(s) exist for GUID '{reference.NormalizedModId}'.");
            }

            return new ReferenceDecision(
                cardRelativePath,
                reference,
                ReferenceOutcome.Indeterminate,
                IsProvisional: true,
                EvidenceProviderPaths: paths,
                DiagnosticCodes: [DiagnosticCode.IncompatibleGame, DiagnosticCode.IncompleteScan],
                Explanation: $"Only incompatible provider(s) were found for GUID '{reference.NormalizedModId}', and provider discovery is incomplete.");
        }

        // Rule 4: Applicable migration hints (never follow or rewrite in v0.1.0).
        if (TryCreateMigrationDecision(inventory, cardRelativePath, reference, isModScanComplete, guidPresent: false) is { } missingGuidMigration)
        {
            return missingGuidMigration;
        }

        // Rule 5: MissingMod requires complete provider discovery.
        if (isModScanComplete)
        {
            return new ReferenceDecision(
                cardRelativePath,
                reference,
                ReferenceOutcome.MissingMod,
                IsProvisional: false,
                EvidenceProviderPaths: [],
                DiagnosticCodes: [],
                Explanation: $"No eligible HS2 provider found for GUID '{reference.NormalizedModId}' under complete provider discovery.");
        }

        return new ReferenceDecision(
            cardRelativePath,
            reference,
            ReferenceOutcome.Indeterminate,
            IsProvisional: true,
            EvidenceProviderPaths: [],
            DiagnosticCodes: [DiagnosticCode.IncompleteScan],
            Explanation: $"No provider found for GUID '{reference.NormalizedModId}', but provider discovery is incomplete.");
    }

    private static ReferenceDecision? TryCreateMigrationDecision(
        ModInventory inventory,
        string cardRelativePath,
        ResourceReference reference,
        bool isModScanComplete,
        bool guidPresent)
    {
        var applicableMigrations = inventory.GetMigrationsForOldGuid(reference.NormalizedModId)
            .Where(m => IsMigrationApplicable(m.Hint, reference))
            .ToList();

        if (applicableMigrations.Count == 0)
        {
            return null;
        }

        var evidencePaths = applicableMigrations
            .Select(static m => m.Provider.RelativePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static p => p, StringComparer.Ordinal)
            .ToImmutableArray();

        var hasResolvedMatch = applicableMigrations.Any(static m => !m.Hint.HasUnresolvedCategory);
        var hasStripAll = applicableMigrations.Any(static m => m.Hint.Type == MigrationType.StripAll);
        var hasReplacement = applicableMigrations.Any(static m => m.Hint.Type is MigrationType.Migrate or MigrationType.MigrateAll);
        var isAmbiguous = applicableMigrations.Count > 1;

        var codesBuilder = ImmutableArray.CreateBuilder<DiagnosticCode>();
        if (!hasResolvedMatch)
        {
            codesBuilder.Add(DiagnosticCode.UnresolvedMigrationCategory);
        }

        if (!isModScanComplete)
        {
            codesBuilder.Add(DiagnosticCode.IncompleteScan);
        }

        var subject = guidPresent
            ? $"Slot ({reference.CategoryNo}, {reference.Slot}) for GUID '{reference.NormalizedModId}' is absent"
            : $"GUID '{reference.NormalizedModId}' is absent";

        string explanation;
        if (isAmbiguous)
        {
            explanation = $"{subject}, and {applicableMigrations.Count} applicable migration rules across {evidencePaths.Length} eligible provider(s) match (ambiguous migration evidence preserved; not executed).";
        }
        else if (hasStripAll && !hasReplacement)
        {
            explanation = $"{subject}, and StripAll migration metadata in {evidencePaths.Length} eligible provider(s) marks this GUID for stripping rather than resource replacement.";
        }
        else if (!hasResolvedMatch)
        {
            explanation = $"{subject}, and migration metadata with an unresolved symbolic category for slot {reference.Slot} may apply.";
        }
        else
        {
            explanation = $"{subject}, and applicable migration metadata in {evidencePaths.Length} eligible provider(s) matches.";
        }

        return new ReferenceDecision(
            cardRelativePath,
            reference,
            ReferenceOutcome.MigrationCandidate,
            IsProvisional: !isModScanComplete,
            EvidenceProviderPaths: evidencePaths,
            DiagnosticCodes: codesBuilder.ToImmutable(),
            Explanation: explanation);
    }

    private static bool IsMigrationApplicable(MigrationHint hint, ResourceReference reference) =>
        hint.Type switch
        {
            MigrationType.MigrateAll or MigrationType.StripAll => true,
            MigrationType.Migrate =>
                hint.IdOld == reference.Slot
                && (hint.ResolvedCategoryNo == reference.CategoryNo || hint.HasUnresolvedCategory),
            _ => false
        };

    private static int CompareDecisions(ReferenceDecision a, ReferenceDecision b)
    {
        var pathCmp = StringComparer.OrdinalIgnoreCase.Compare(a.CardRelativePath, b.CardRelativePath);
        if (pathCmp != 0)
        {
            return pathCmp;
        }

        pathCmp = StringComparer.Ordinal.Compare(a.CardRelativePath, b.CardRelativePath);
        if (pathCmp != 0)
        {
            return pathCmp;
        }

        return a.Reference.SourceOrdinal.CompareTo(b.Reference.SourceOrdinal);
    }
}
