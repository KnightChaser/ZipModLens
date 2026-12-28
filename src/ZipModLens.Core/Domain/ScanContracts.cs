using System.Collections.Immutable;

namespace ZipModLens.Core.Domain;

/// <summary>
/// Outcome of reading an individual archive or card file.
/// </summary>
public enum FileResultStatus
{
    Succeeded = 0,
    Skipped = 1,
    Failed = 2
}

/// <summary>
/// Immutable per-file read result carrying status, optional parsed payload, and diagnostics.
/// </summary>
public sealed record FileResult<T>(
    string RelativePath,
    string FullPath,
    FileResultStatus Status,
    T? Value,
    ImmutableArray<Diagnostic> Diagnostics);

/// <summary>
/// Resolution outcome for a single card UAR reference.
/// </summary>
public enum ReferenceOutcome
{
    Resolved = 0,
    MissingMod = 1,
    MissingResource = 2,
    IncompatibleGame = 3,
    MigrationCandidate = 4,
    Indeterminate = 5
}

/// <summary>
/// Immutable resolution decision and evidence for one card reference.
/// </summary>
public sealed record ReferenceDecision(
    string CardRelativePath,
    ResourceReference Reference,
    ReferenceOutcome Outcome,
    bool IsProvisional,
    ImmutableArray<string> EvidenceProviderPaths,
    ImmutableArray<DiagnosticCode> DiagnosticCodes,
    string Explanation);

/// <summary>
/// Reverse lookup entry mapping a normalized mod GUID to distinct cards and raw reference occurrences.
/// </summary>
public sealed record ReverseLookupEntry(
    string NormalizedModId,
    int DistinctCardCount,
    int TotalReferenceCount,
    ImmutableArray<ReferenceDecision> References);

/// <summary>
/// Completion state of a scan run.
/// </summary>
public enum ScanCompletionState
{
    Completed = 0,
    Partial = 1,
    Cancelled = 2
}

/// <summary>
/// Immutable root directories captured at the start of a scan.
/// </summary>
public sealed record ScanScope(
    string? GameRoot,
    string ModsRoot,
    string CardsRoot);

/// <summary>
/// Separate file counters for attempted, succeeded, skipped, and failed inputs.
/// </summary>
public readonly record struct FileCounts(
    int Attempted,
    int Succeeded,
    int Skipped,
    int Failed);

/// <summary>
/// Explicit separation of provider discovery, resource coverage, and card discovery completeness.
/// </summary>
public sealed record ScanCompleteness(
    bool IsProviderDiscoveryComplete,
    bool IsResourceCoverageComplete,
    bool IsCardDiscoveryComplete,
    int IncompleteResourceCoverageArchiveCount);

/// <summary>
/// Immutable snapshot published for UI rendering and deterministic export.
/// Never retains open file handles or streams.
/// </summary>
public sealed record ScanSnapshot(
    Guid ScanId,
    DateTimeOffset CompletedAtUtc,
    ScanScope Scope,
    ScanCompletionState CompletionState,
    FileCounts ModFileCounts,
    FileCounts CardFileCounts,
    ImmutableArray<FileResult<ModProvider>> ModFiles,
    ImmutableArray<FileResult<CardDocument>> CardFiles,
    ImmutableArray<ReferenceDecision> Decisions,
    ImmutableArray<ReverseLookupEntry> ReverseIndex,
    ImmutableArray<Diagnostic> ScanDiagnostics,
    ScanCompleteness? Completeness = null);
