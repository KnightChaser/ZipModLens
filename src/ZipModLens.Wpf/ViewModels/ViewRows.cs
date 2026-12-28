using ZipModLens.Core.Domain;

namespace ZipModLens.Wpf.ViewModels;

public sealed record ModInventoryRow(
    string RelativePath,
    FileResultStatus Status,
    string Guid,
    string Name,
    string Version,
    string Author,
    string Compatibility,
    int ResourceKeyCount,
    string Coverage,
    bool IsDuplicateGuid,
    int DiagnosticCount);

public sealed record CardSummaryRow(
    string RelativePath,
    FileResultStatus Status,
    string Origin,
    string UarPresence,
    int ReferenceCount,
    int DistinctGuidCount,
    bool IsComplete,
    int DiagnosticCount,
    FileResult<CardDocument> Source);

public sealed record DependencyRow(
    string CardRelativePath,
    string ModId,
    int CategoryNo,
    int Slot,
    int? LocalSlot,
    string Property,
    ReferenceOutcome Outcome,
    bool IsProvisional,
    string ProviderPaths,
    string DiagnosticCodes,
    string Explanation);

public sealed record ReverseLookupRow(
    string ModId,
    int DistinctCardCount,
    int TotalReferenceCount,
    IReadOnlyList<DependencyRow> References);

public sealed record DiagnosticRow(
    DiagnosticSeverity Severity,
    DiagnosticCode Code,
    DiagnosticStage Stage,
    string SourcePath,
    long? Offset,
    string Message);
