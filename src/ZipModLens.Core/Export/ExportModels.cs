using System.Text.Json.Serialization;
using ZipModLens.Core.Domain;

namespace ZipModLens.Core.Export;

/// <summary>
/// Options controlling snapshot export output. Local absolute paths are excluded by default.
/// </summary>
public sealed record ExportOptions(bool IncludeAbsolutePaths = false)
{
    public static ExportOptions Default { get; } = new(IncludeAbsolutePaths: false);
}

/// <summary>
/// Explicit JSON export root DTO decoupled from internal domain models.
/// </summary>
public sealed record JsonExportDocument(
    int SchemaVersion,
    Guid ScanId,
    DateTimeOffset CompletedAtUtc,
    ScanCompletionState CompletionState,
    ExportCompletenessDto? Completeness,
    ExportScopeDto Scope,
    ExportFileCountsDto ModFileCounts,
    ExportFileCountsDto CardFileCounts,
    IReadOnlyList<ExportModFileDto> ModFiles,
    IReadOnlyList<ExportCardFileDto> CardFiles,
    IReadOnlyList<ExportReferenceDecisionDto> Decisions,
    IReadOnlyList<ExportReverseLookupDto> ReverseIndex,
    IReadOnlyList<ExportDiagnosticDto> ScanDiagnostics);

public sealed record ExportCompletenessDto(
    bool IsProviderDiscoveryComplete,
    bool IsResourceCoverageComplete,
    bool IsCardDiscoveryComplete,
    int IncompleteResourceCoverageArchiveCount);

public sealed record ExportScopeDto(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GameRoot,
    string ModsRoot,
    string CardsRoot);

public sealed record ExportFileCountsDto(
    int Attempted,
    int Succeeded,
    int Skipped,
    int Failed);

public sealed record ExportModFileDto(
    string RelativePath,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FullPath,
    FileResultStatus Status,
    ExportModProviderDto? Value,
    IReadOnlyList<ExportDiagnosticDto> Diagnostics);

public sealed record ExportModProviderDto(
    string RelativePath,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FullPath,
    ExportModManifestDto Manifest,
    GameCompatibilityStatus Compatibility,
    IReadOnlyList<ExportResourceKeyDto> ResourceKeys,
    ExportListCoverageDto Coverage,
    bool IsDuplicateGuid);

public sealed record ExportModManifestDto(
    int SchemaVersion,
    string RawGuid,
    string NormalizedGuid,
    string? Name,
    string? Version,
    string? Author,
    string? Website,
    string? Description,
    IReadOnlyList<string> DeclaredGames,
    IReadOnlyList<ExportMigrationHintDto> MigrationHints);

public sealed record ExportMigrationHintDto(
    MigrationType Type,
    string GuidOld,
    string? GuidNew,
    string? RawCategory,
    int? ResolvedCategoryNo,
    int? IdOld,
    int? IdNew);

public sealed record ExportResourceKeyDto(
    int CategoryNo,
    int Slot);

public sealed record ExportListCoverageDto(
    CategoryCoverageState OverallState,
    IReadOnlyDictionary<int, CategoryCoverageState> CategoryStates,
    bool HasUnknownCategoryFailure,
    int ApplicableCsvCount,
    int FailedCsvCount);

public sealed record ExportCardFileDto(
    string RelativePath,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FullPath,
    FileResultStatus Status,
    ExportCardDocumentDto? Value,
    IReadOnlyList<ExportDiagnosticDto> Diagnostics);

public sealed record ExportCardDocumentDto(
    string RelativePath,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FullPath,
    string Marker,
    string LoadVersion,
    CardOriginEvidence OriginEvidence,
    UarPresence UarPresence,
    IReadOnlyList<ExportResourceReferenceDto> References,
    bool IsComplete);

public sealed record ExportResourceReferenceDto(
    string RawModId,
    string NormalizedModId,
    int CategoryNo,
    int Slot,
    int? LocalSlot,
    string? Property,
    int SourceOrdinal);

public sealed record ExportReferenceDecisionDto(
    string CardRelativePath,
    ExportResourceReferenceDto Reference,
    ReferenceOutcome Outcome,
    bool IsProvisional,
    IReadOnlyList<string> EvidenceProviderPaths,
    IReadOnlyList<DiagnosticCode> DiagnosticCodes,
    string Explanation);

public sealed record ExportReverseLookupDto(
    string NormalizedModId,
    int DistinctCardCount,
    int TotalReferenceCount,
    IReadOnlyList<ExportReferenceDecisionDto> References);

public sealed record ExportDiagnosticDto(
    DiagnosticCode Code,
    DiagnosticSeverity Severity,
    string SourcePath,
    DiagnosticStage Stage,
    string Message,
    long? Offset);
