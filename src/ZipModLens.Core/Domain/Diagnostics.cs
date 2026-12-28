namespace ZipModLens.Core.Domain;

/// <summary>
/// Severity level for a file or scan diagnostic.
/// </summary>
public enum DiagnosticSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2
}

/// <summary>
/// Pipeline stage at which a diagnostic was produced.
/// </summary>
public enum DiagnosticStage
{
    Discovery = 0,
    Archive = 1,
    Manifest = 2,
    CsvList = 3,
    Png = 4,
    CardEnvelope = 5,
    BlockDirectory = 6,
    ExtendedSave = 7,
    UniversalAutoResolver = 8,
    Resolution = 9,
    Export = 10
}

/// <summary>
/// Structured diagnostic codes used across readers, indexers, and resolvers.
/// </summary>
public enum DiagnosticCode
{
    None = 0,
    InvalidArchive = 1,
    MissingManifest = 2,
    AmbiguousManifest = 3,
    MissingGuid = 4,
    ProhibitedXmlDtd = 5,
    UnsupportedFormat = 6,
    ParseError = 7,
    SizeLimitExceeded = 8,
    DepthLimitExceeded = 9,
    CollectionLimitExceeded = 10,
    UnexpectedCsvLayout = 11,
    MalformedCsvRow = 12,
    QuotedCsvFieldWarning = 13,
    ImageOnlyPng = 14,
    InvalidBlockInterval = 15,
    OverlappingBlocks = 16,
    DuplicateKkexDescriptor = 17,
    UnsupportedKkexVersion = 18,
    TrailingDataAfterPayload = 19,
    LegacyUarKeyUsed = 20,
    AmbiguousUarPluginData = 21,
    IncompatibleGame = 22,
    DuplicateGuid = 23,
    IncompleteScan = 24,
    IncompleteListCoverage = 25,
    UnresolvedMigrationCategory = 26,
    AccessDenied = 27,
    IoError = 28,
    Cancelled = 29
}

/// <summary>
/// Immutable diagnostic record describing a warning, failure, or evidence caveat.
/// </summary>
public sealed record Diagnostic(
    DiagnosticCode Code,
    DiagnosticSeverity Severity,
    string SourcePath,
    DiagnosticStage Stage,
    string Message,
    long? Offset = null);
