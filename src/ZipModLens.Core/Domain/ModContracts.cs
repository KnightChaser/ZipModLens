using System.Collections.Immutable;

namespace ZipModLens.Core.Domain;

/// <summary>
/// HS2 compatibility classification derived from manifest game declarations.
/// </summary>
public enum GameCompatibilityStatus
{
    /// <summary>
    /// No game restriction was declared; eligible for HS2.
    /// </summary>
    Universal = 0,

    /// <summary>
    /// At least one declared game matches an HS2 alias; eligible for HS2.
    /// </summary>
    CompatibleHs2 = 1,

    /// <summary>
    /// One or more games were declared and none match HS2; excluded from eligible resolution.
    /// </summary>
    IncompatibleGame = 2
}

/// <summary>
/// Sideloader migration rule type declared in manifest migration metadata.
/// </summary>
public enum MigrationType
{
    Migrate = 0,
    MigrateAll = 1,
    StripAll = 2
}

/// <summary>
/// Immutable migration hint parsed from a zipmod manifest.
/// </summary>
public sealed record MigrationHint(
    MigrationType Type,
    string GuidOld,
    string? GuidNew,
    string? RawCategory,
    int? ResolvedCategoryNo,
    int? IdOld,
    int? IdNew)
{
    /// <summary>
    /// Indicates whether a <see cref="MigrationType.Migrate"/> hint specifies a non-numeric category
    /// that could not be mapped offline to an integer category number.
    /// </summary>
    public bool HasUnresolvedCategory =>
        Type == MigrationType.Migrate
        && !string.IsNullOrWhiteSpace(RawCategory)
        && ResolvedCategoryNo is null;
}

/// <summary>
/// Immutable metadata parsed from a zipmod root <c>manifest.xml</c>.
/// </summary>
public sealed record ModManifest(
    int SchemaVersion,
    string RawGuid,
    string NormalizedGuid,
    string? Name,
    string? Version,
    string? Author,
    string? Website,
    string? Description,
    ImmutableArray<string> DeclaredGames,
    ImmutableArray<MigrationHint> MigrationHints);

/// <summary>
/// Coverage certainty state for character resource list indexing.
/// </summary>
public enum CategoryCoverageState
{
    /// <summary>
    /// Coverage is unknown (lists were not inspected or enumeration failed).
    /// </summary>
    Unknown = 0,

    /// <summary>
    /// One or more list files failed to parse or used an unsupported layout; negative absence cannot be proven.
    /// </summary>
    Incomplete = 1,

    /// <summary>
    /// All relevant list files were parsed cleanly; absence of a slot is conclusive for this provider.
    /// </summary>
    Complete = 2
}

/// <summary>
/// Immutable record of character CSV list coverage for a mod provider.
/// Explicitly distinguishes unknown coverage, zero applicable CSVs, known-category failures,
/// and unknown-category CSV failures.
/// </summary>
public sealed record ListCoverage(
    CategoryCoverageState OverallState,
    ImmutableDictionary<int, CategoryCoverageState> CategoryStates,
    bool HasUnknownCategoryFailure = false,
    int ApplicableCsvCount = 0,
    int FailedCsvCount = 0)
{
    /// <summary>
    /// Coverage instance representing an uninspected or unknown list state.
    /// </summary>
    public static ListCoverage Unknown { get; } = new(
        CategoryCoverageState.Unknown,
        ImmutableDictionary<int, CategoryCoverageState>.Empty);

    /// <summary>
    /// Coverage instance representing a completely inspected archive with zero character list files.
    /// </summary>
    public static ListCoverage CompleteEmpty { get; } = new(
        CategoryCoverageState.Complete,
        ImmutableDictionary<int, CategoryCoverageState>.Empty,
        HasUnknownCategoryFailure: false,
        ApplicableCsvCount: 0,
        FailedCsvCount: 0);

    /// <summary>
    /// Evaluates the effective coverage state for a specific category number.
    /// If any CSV failed before its category could be identified (e.g. decompression or row-1 header failure),
    /// every category is conservatively reported as <see cref="CategoryCoverageState.Incomplete"/>.
    /// </summary>
    public CategoryCoverageState GetCategoryCoverage(int categoryNo)
    {
        if (HasUnknownCategoryFailure)
        {
            return CategoryCoverageState.Incomplete;
        }

        if (CategoryStates.TryGetValue(categoryNo, out var specificState))
        {
            return specificState;
        }

        return OverallState switch
        {
            CategoryCoverageState.Complete => CategoryCoverageState.Complete,
            CategoryCoverageState.Incomplete => CategoryCoverageState.Incomplete,
            _ => CategoryCoverageState.Unknown
        };
    }

    /// <summary>
    /// Returns <see langword="true"/> only when the requested category has verified complete coverage.
    /// </summary>
    public bool IsCategoryComplete(int categoryNo) =>
        GetCategoryCoverage(categoryNo) == CategoryCoverageState.Complete;
}

/// <summary>
/// Immutable representation of a scanned zipmod provider.
/// </summary>
public sealed record ModProvider(
    string RelativePath,
    string FullPath,
    ModManifest Manifest,
    GameCompatibilityStatus Compatibility,
    ImmutableHashSet<ResourceKey> ResourceKeys,
    ListCoverage Coverage,
    bool IsDuplicateGuid = false)
{
    /// <summary>
    /// Returns <see langword="true"/> if this provider is eligible for HS2 resolution.
    /// </summary>
    public bool IsEligibleForHs2 =>
        Compatibility is GameCompatibilityStatus.Universal or GameCompatibilityStatus.CompatibleHs2;
}
