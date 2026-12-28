using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ZipModLens.Core.Domain;

namespace ZipModLens.Core.Export;

/// <summary>
/// Exports an immutable <see cref="ScanSnapshot"/> to deterministic JSON (<c>schemaVersion = 1</c>)
/// or UTF-8 CSV with spreadsheet formula neutralization, writing atomically via temporary files
/// strictly outside the scanned input trees. Local absolute paths are excluded by default.
/// </summary>
public static partial class SnapshotExporter
{
    public const int JsonSchemaVersion = 1;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    [GeneratedRegex(@"(?:[A-Za-z]:\\|\\\\[^\\\s'""]+\\)[^\s'""<>|]*", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsAbsolutePathRegex();

    /// <summary>
    /// Ensures <paramref name="outputPath"/> is not located inside any scanned input root.
    /// </summary>
    public static void EnsureOutsideInputTrees(string outputPath, ScanScope scope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(scope);

        var fullOutput = Path.GetFullPath(outputPath);

        CheckNotInside(fullOutput, scope.GameRoot, "game root");
        CheckNotInside(fullOutput, scope.ModsRoot, "mods root");
        CheckNotInside(fullOutput, scope.CardsRoot, "cards root");
    }

    /// <summary>
    /// Exports <paramref name="snapshot"/> as deterministic JSON under <c>schemaVersion = 1</c>,
    /// streaming directly to a temporary file before atomic commit.
    /// </summary>
    public static void ExportJson(ScanSnapshot snapshot, string outputPath, ExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        EnsureOutsideInputTrees(outputPath, snapshot.Scope);

        var payload = BuildJsonPayload(snapshot, options ?? ExportOptions.Default);
        WriteAtomicFile(outputPath, tempStream =>
        {
            JsonSerializer.Serialize(tempStream, payload, JsonOptions);
        });
    }

    /// <summary>
    /// Asynchronously exports <paramref name="snapshot"/> as deterministic JSON via streaming serialization
    /// to a temporary file before atomic commit, preserving any existing destination file on cancellation or failure.
    /// </summary>
    public static async Task ExportJsonAsync(
        ScanSnapshot snapshot,
        string outputPath,
        CancellationToken cancellationToken = default,
        ExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        EnsureOutsideInputTrees(outputPath, snapshot.Scope);
        cancellationToken.ThrowIfCancellationRequested();

        var payload = BuildJsonPayload(snapshot, options ?? ExportOptions.Default);
        await WriteAtomicFileAsync(
            outputPath,
            async (tempStream, ct) =>
            {
                await JsonSerializer.SerializeAsync(tempStream, payload, JsonOptions, ct).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Exports <paramref name="snapshot"/> as deterministic UTF-8 CSV with quoted fields,
    /// streaming rows incrementally to a temporary file before atomic commit.
    /// </summary>
    public static void ExportCsv(ScanSnapshot snapshot, string outputPath, ExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        EnsureOutsideInputTrees(outputPath, snapshot.Scope);
        var activeOptions = options ?? ExportOptions.Default;

        WriteAtomicFile(outputPath, tempStream =>
        {
            using var writer = new StreamWriter(tempStream, Utf8NoBom, bufferSize: 65536, leaveOpen: true);
            WriteCsvRowsSync(writer, snapshot, activeOptions.IncludeAbsolutePaths);
            writer.Flush();
        });
    }

    /// <summary>
    /// Asynchronously streams <paramref name="snapshot"/> as deterministic UTF-8 CSV to a temporary file
    /// before atomic commit, preserving any existing destination file on cancellation or failure.
    /// </summary>
    public static async Task ExportCsvAsync(
        ScanSnapshot snapshot,
        string outputPath,
        CancellationToken cancellationToken = default,
        ExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        EnsureOutsideInputTrees(outputPath, snapshot.Scope);
        var activeOptions = options ?? ExportOptions.Default;
        cancellationToken.ThrowIfCancellationRequested();

        await WriteAtomicFileAsync(
            outputPath,
            async (tempStream, ct) =>
            {
                await using var writer = new StreamWriter(tempStream, Utf8NoBom, bufferSize: 65536, leaveOpen: true);
                await WriteCsvRowsAsync(writer, snapshot, activeOptions.IncludeAbsolutePaths, ct).ConfigureAwait(false);
                await writer.FlushAsync(ct).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Projects an immutable <see cref="ScanSnapshot"/> into an explicit <see cref="JsonExportDocument"/> DTO
    /// independent of internal domain models.
    /// </summary>
    public static JsonExportDocument BuildJsonPayload(ScanSnapshot snapshot, ExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var activeOptions = options ?? ExportOptions.Default;
        var includeAbs = activeOptions.IncludeAbsolutePaths;
        var scope = snapshot.Scope;

        var exportScope = includeAbs
            ? new ExportScopeDto(scope.GameRoot, scope.ModsRoot, scope.CardsRoot)
            : new ExportScopeDto(GameRoot: null, ModsRoot: "<mods>", CardsRoot: "<cards>");

        var completeness = snapshot.Completeness is null
            ? null
            : new ExportCompletenessDto(
                snapshot.Completeness.IsProviderDiscoveryComplete,
                snapshot.Completeness.IsResourceCoverageComplete,
                snapshot.Completeness.IsCardDiscoveryComplete,
                snapshot.Completeness.IncompleteResourceCoverageArchiveCount);

        var modFiles = snapshot.ModFiles
            .Select(f => new ExportModFileDto(
                RelativePath: SanitizeRelativePath(f.RelativePath, scope, includeAbs),
                FullPath: includeAbs ? f.FullPath : null,
                Status: f.Status,
                Value: f.Value is null ? null : ProjectModProvider(f.Value, scope, includeAbs),
                Diagnostics: f.Diagnostics.Select(d => ProjectDiagnostic(d, scope, includeAbs)).ToArray()))
            .ToArray();

        var cardFiles = snapshot.CardFiles
            .Select(f => new ExportCardFileDto(
                RelativePath: SanitizeRelativePath(f.RelativePath, scope, includeAbs),
                FullPath: includeAbs ? f.FullPath : null,
                Status: f.Status,
                Value: f.Value is null ? null : ProjectCardDocument(f.Value, scope, includeAbs),
                Diagnostics: f.Diagnostics.Select(d => ProjectDiagnostic(d, scope, includeAbs)).ToArray()))
            .ToArray();

        var decisions = snapshot.Decisions
            .Select(d => ProjectDecision(d, scope, includeAbs))
            .ToArray();

        var reverseIndex = snapshot.ReverseIndex
            .Select(r => new ExportReverseLookupDto(
                NormalizedModId: r.NormalizedModId,
                DistinctCardCount: r.DistinctCardCount,
                TotalReferenceCount: r.TotalReferenceCount,
                References: r.References.Select(d => ProjectDecision(d, scope, includeAbs)).ToArray()))
            .ToArray();

        var scanDiagnostics = snapshot.ScanDiagnostics
            .Select(d => ProjectDiagnostic(d, scope, includeAbs))
            .ToArray();

        return new JsonExportDocument(
            SchemaVersion: JsonSchemaVersion,
            ScanId: snapshot.ScanId,
            CompletedAtUtc: snapshot.CompletedAtUtc,
            CompletionState: snapshot.CompletionState,
            Completeness: completeness,
            Scope: exportScope,
            ModFileCounts: new ExportFileCountsDto(
                snapshot.ModFileCounts.Attempted,
                snapshot.ModFileCounts.Succeeded,
                snapshot.ModFileCounts.Skipped,
                snapshot.ModFileCounts.Failed),
            CardFileCounts: new ExportFileCountsDto(
                snapshot.CardFileCounts.Attempted,
                snapshot.CardFileCounts.Succeeded,
                snapshot.CardFileCounts.Skipped,
                snapshot.CardFileCounts.Failed),
            ModFiles: modFiles,
            CardFiles: cardFiles,
            Decisions: decisions,
            ReverseIndex: reverseIndex,
            ScanDiagnostics: scanDiagnostics);
    }

    private static ExportModProviderDto ProjectModProvider(ModProvider provider, ScanScope scope, bool includeAbs) =>
        new(
            RelativePath: SanitizeRelativePath(provider.RelativePath, scope, includeAbs),
            FullPath: includeAbs ? provider.FullPath : null,
            Manifest: new ExportModManifestDto(
                SchemaVersion: provider.Manifest.SchemaVersion,
                RawGuid: provider.Manifest.RawGuid,
                NormalizedGuid: provider.Manifest.NormalizedGuid,
                Name: provider.Manifest.Name,
                Version: provider.Manifest.Version,
                Author: provider.Manifest.Author,
                Website: provider.Manifest.Website,
                Description: provider.Manifest.Description,
                DeclaredGames: [.. provider.Manifest.DeclaredGames],
                MigrationHints: provider.Manifest.MigrationHints
                    .Select(static h => new ExportMigrationHintDto(
                        h.Type, h.GuidOld, h.GuidNew, h.RawCategory, h.ResolvedCategoryNo, h.IdOld, h.IdNew))
                    .ToArray()),
            Compatibility: provider.Compatibility,
            ResourceKeys: provider.ResourceKeys
                .OrderBy(static k => k.CategoryNo)
                .ThenBy(static k => k.Slot)
                .Select(static k => new ExportResourceKeyDto(k.CategoryNo, k.Slot))
                .ToArray(),
            Coverage: new ExportListCoverageDto(
                provider.Coverage.OverallState,
                provider.Coverage.CategoryStates
                    .OrderBy(static kv => kv.Key)
                    .ToDictionary(static kv => kv.Key, static kv => kv.Value),
                provider.Coverage.HasUnknownCategoryFailure,
                provider.Coverage.ApplicableCsvCount,
                provider.Coverage.FailedCsvCount),
            IsDuplicateGuid: provider.IsDuplicateGuid);

    private static ExportCardDocumentDto ProjectCardDocument(CardDocument card, ScanScope scope, bool includeAbs) =>
        new(
            RelativePath: SanitizeRelativePath(card.RelativePath, scope, includeAbs),
            FullPath: includeAbs ? card.FullPath : null,
            Marker: card.Marker,
            LoadVersion: card.LoadVersion,
            OriginEvidence: card.OriginEvidence,
            UarPresence: card.UarPresence,
            References: card.References.Select(ProjectReference).ToArray(),
            IsComplete: card.IsComplete);

    private static ExportResourceReferenceDto ProjectReference(ResourceReference r) =>
        new(r.RawModId, r.NormalizedModId, r.CategoryNo, r.Slot, r.LocalSlot, r.Property, r.SourceOrdinal);

    private static ExportReferenceDecisionDto ProjectDecision(ReferenceDecision d, ScanScope scope, bool includeAbs) =>
        new(
            CardRelativePath: SanitizeRelativePath(d.CardRelativePath, scope, includeAbs),
            Reference: ProjectReference(d.Reference),
            Outcome: d.Outcome,
            IsProvisional: d.IsProvisional,
            EvidenceProviderPaths: d.EvidenceProviderPaths
                .Select(p => SanitizeRelativePath(p, scope, includeAbs))
                .ToArray(),
            DiagnosticCodes: [.. d.DiagnosticCodes],
            Explanation: SanitizeFreeText(d.Explanation, scope, includeAbs));

    private static ExportDiagnosticDto ProjectDiagnostic(Diagnostic d, ScanScope scope, bool includeAbs) =>
        new(
            Code: d.Code,
            Severity: d.Severity,
            SourcePath: SanitizeRelativePath(d.SourcePath, scope, includeAbs),
            Stage: d.Stage,
            Message: SanitizeFreeText(d.Message, scope, includeAbs),
            Offset: d.Offset);

    private static string SanitizeRelativePath(string path, ScanScope scope, bool includeAbs)
    {
        if (includeAbs || string.IsNullOrEmpty(path))
        {
            return path;
        }

        if (!Path.IsPathRooted(path))
        {
            return path.Replace('\\', '/');
        }

        var normalized = Path.GetFullPath(path);
        if (TryMakeRelative(scope.ModsRoot, normalized, out var relMod))
        {
            return relMod;
        }

        if (TryMakeRelative(scope.CardsRoot, normalized, out var relCard))
        {
            return relCard;
        }

        if (!string.IsNullOrWhiteSpace(scope.GameRoot) && TryMakeRelative(scope.GameRoot, normalized, out var relGame))
        {
            return relGame;
        }

        return "<redacted-path>";
    }

    private static string SanitizeFreeText(string text, ScanScope scope, bool includeAbs)
    {
        if (includeAbs || string.IsNullOrEmpty(text))
        {
            return text;
        }

        var sanitized = text;
        sanitized = ReplaceRootVariants(sanitized, scope.ModsRoot, "<mods>");
        sanitized = ReplaceRootVariants(sanitized, scope.CardsRoot, "<cards>");
        if (!string.IsNullOrWhiteSpace(scope.GameRoot))
        {
            sanitized = ReplaceRootVariants(sanitized, scope.GameRoot, "<game>");
        }

        return WindowsAbsolutePathRegex().Replace(sanitized, "<redacted-path>");
    }

    private static string ReplaceRootVariants(string text, string root, string token)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return text;
        }

        var full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var forward = full.Replace('\\', '/');
        var result = text.Replace(full, token, StringComparison.OrdinalIgnoreCase);
        if (!string.Equals(forward, full, StringComparison.Ordinal))
        {
            result = result.Replace(forward, token, StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }

    private static bool TryMakeRelative(string root, string fullPath, out string relative)
    {
        relative = string.Empty;
        if (string.IsNullOrWhiteSpace(root))
        {
            return false;
        }

        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(fullPath, fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            relative = ".";
            return true;
        }

        var prefix = fullRoot + Path.DirectorySeparatorChar;
        if (fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            relative = fullPath[prefix.Length..].Replace('\\', '/');
            return true;
        }

        return false;
    }

    private static void WriteCsvRowsSync(TextWriter writer, ScanSnapshot snapshot, bool includeAbs)
    {
        var lineBuffer = new StringBuilder(256);
        writer.WriteLine("scanState,cardPath,modId,categoryNo,slot,property,outcome,providerPath,diagnosticCode");

        var scanState = snapshot.CompletionState.ToString();
        var scope = snapshot.Scope;

        foreach (var d in snapshot.Decisions)
        {
            FormatCsvRow(
                lineBuffer,
                scanState,
                SanitizeRelativePath(d.CardRelativePath, scope, includeAbs),
                d.Reference.RawModId,
                d.Reference.CategoryNo.ToString(CultureInfo.InvariantCulture),
                d.Reference.Slot.ToString(CultureInfo.InvariantCulture),
                d.Reference.Property ?? string.Empty,
                d.Outcome.ToString(),
                string.Join("; ", d.EvidenceProviderPaths.Select(p => SanitizeRelativePath(p, scope, includeAbs))),
                string.Join("; ", d.DiagnosticCodes));
            writer.WriteLine(lineBuffer);
        }

        foreach (var failedCard in snapshot.CardFiles
            .Where(static f => f.Status == FileResultStatus.Failed)
            .OrderBy(static f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static f => f.RelativePath, StringComparer.Ordinal))
        {
            var codes = string.Join("; ", failedCard.Diagnostics.Select(static d => d.Code.ToString()).Distinct());
            FormatCsvRow(
                lineBuffer,
                scanState,
                SanitizeRelativePath(failedCard.RelativePath, scope, includeAbs),
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                "CardFailed",
                string.Empty,
                codes);
            writer.WriteLine(lineBuffer);
        }

        foreach (var failedMod in snapshot.ModFiles
            .Where(static f => f.Status == FileResultStatus.Failed)
            .OrderBy(static f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static f => f.RelativePath, StringComparer.Ordinal))
        {
            var codes = string.Join("; ", failedMod.Diagnostics.Select(static d => d.Code.ToString()).Distinct());
            FormatCsvRow(
                lineBuffer,
                scanState,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                "ModFailed",
                SanitizeRelativePath(failedMod.RelativePath, scope, includeAbs),
                codes);
            writer.WriteLine(lineBuffer);
        }

        foreach (var incompleteMod in snapshot.ModFiles
            .Where(static f => f.Status == FileResultStatus.Succeeded && f.Value is { Coverage.OverallState: not CategoryCoverageState.Complete })
            .OrderBy(static f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static f => f.RelativePath, StringComparer.Ordinal))
        {
            var codes = string.Join("; ", incompleteMod.Diagnostics
                .Select(static d => d.Code.ToString())
                .Append(nameof(DiagnosticCode.IncompleteListCoverage))
                .Distinct());
            FormatCsvRow(
                lineBuffer,
                scanState,
                string.Empty,
                incompleteMod.Value!.Manifest.RawGuid,
                string.Empty,
                string.Empty,
                string.Empty,
                "ModIncompleteCoverage",
                SanitizeRelativePath(incompleteMod.RelativePath, scope, includeAbs),
                codes);
            writer.WriteLine(lineBuffer);
        }
    }

    private static async Task WriteCsvRowsAsync(StreamWriter writer, ScanSnapshot snapshot, bool includeAbs, CancellationToken cancellationToken)
    {
        var lineBuffer = new StringBuilder(256);
        await writer.WriteLineAsync("scanState,cardPath,modId,categoryNo,slot,property,outcome,providerPath,diagnosticCode".AsMemory(), cancellationToken).ConfigureAwait(false);

        var scanState = snapshot.CompletionState.ToString();
        var scope = snapshot.Scope;

        foreach (var d in snapshot.Decisions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FormatCsvRow(
                lineBuffer,
                scanState,
                SanitizeRelativePath(d.CardRelativePath, scope, includeAbs),
                d.Reference.RawModId,
                d.Reference.CategoryNo.ToString(CultureInfo.InvariantCulture),
                d.Reference.Slot.ToString(CultureInfo.InvariantCulture),
                d.Reference.Property ?? string.Empty,
                d.Outcome.ToString(),
                string.Join("; ", d.EvidenceProviderPaths.Select(p => SanitizeRelativePath(p, scope, includeAbs))),
                string.Join("; ", d.DiagnosticCodes));
            await writer.WriteLineAsync(lineBuffer, cancellationToken).ConfigureAwait(false);
        }

        foreach (var failedCard in snapshot.CardFiles
            .Where(static f => f.Status == FileResultStatus.Failed)
            .OrderBy(static f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static f => f.RelativePath, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var codes = string.Join("; ", failedCard.Diagnostics.Select(static d => d.Code.ToString()).Distinct());
            FormatCsvRow(
                lineBuffer,
                scanState,
                SanitizeRelativePath(failedCard.RelativePath, scope, includeAbs),
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                "CardFailed",
                string.Empty,
                codes);
            await writer.WriteLineAsync(lineBuffer, cancellationToken).ConfigureAwait(false);
        }

        foreach (var failedMod in snapshot.ModFiles
            .Where(static f => f.Status == FileResultStatus.Failed)
            .OrderBy(static f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static f => f.RelativePath, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var codes = string.Join("; ", failedMod.Diagnostics.Select(static d => d.Code.ToString()).Distinct());
            FormatCsvRow(
                lineBuffer,
                scanState,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                "ModFailed",
                SanitizeRelativePath(failedMod.RelativePath, scope, includeAbs),
                codes);
            await writer.WriteLineAsync(lineBuffer, cancellationToken).ConfigureAwait(false);
        }

        foreach (var incompleteMod in snapshot.ModFiles
            .Where(static f => f.Status == FileResultStatus.Succeeded && f.Value is { Coverage.OverallState: not CategoryCoverageState.Complete })
            .OrderBy(static f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static f => f.RelativePath, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var codes = string.Join("; ", incompleteMod.Diagnostics
                .Select(static d => d.Code.ToString())
                .Append(nameof(DiagnosticCode.IncompleteListCoverage))
                .Distinct());
            FormatCsvRow(
                lineBuffer,
                scanState,
                string.Empty,
                incompleteMod.Value!.Manifest.RawGuid,
                string.Empty,
                string.Empty,
                string.Empty,
                "ModIncompleteCoverage",
                SanitizeRelativePath(incompleteMod.RelativePath, scope, includeAbs),
                codes);
            await writer.WriteLineAsync(lineBuffer, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Neutralizes leading spreadsheet formula trigger characters (<c>=</c>, <c>+</c>, <c>-</c>, <c>@</c>, tab, CR)
    /// by prefixing a single quote (<c>'</c>).
    /// </summary>
    public static string NeutralizeSpreadsheetFormula(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var first = value[0];
        if (first is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            return "'" + value;
        }

        return value;
    }

    private static void FormatCsvRow(StringBuilder sb, params string[] fields)
    {
        sb.Clear();
        for (var i = 0; i < fields.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            var safe = NeutralizeSpreadsheetFormula(fields[i]);
            sb.Append('"');
            sb.Append(safe.Replace("\"", "\"\"", StringComparison.Ordinal));
            sb.Append('"');
        }
    }

    private static void WriteAtomicFile(string outputPath, Action<Stream> writeBody)
    {
        var fullOutput = Path.GetFullPath(outputPath);
        var directory = Path.GetDirectoryName(fullOutput)
            ?? throw new InvalidOperationException("Export path must include a directory.");

        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullOutput)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 65536, FileOptions.SequentialScan))
            {
                writeBody(stream);
                stream.Flush();
            }

            File.Move(tempPath, fullOutput, overwrite: true);
        }
        catch
        {
            TryDeleteTempFile(tempPath);
            throw;
        }
    }

    private static async Task WriteAtomicFileAsync(
        string outputPath,
        Func<Stream, CancellationToken, Task> writeBodyAsync,
        CancellationToken cancellationToken)
    {
        var fullOutput = Path.GetFullPath(outputPath);
        var directory = Path.GetDirectoryName(fullOutput)
            ?? throw new InvalidOperationException("Export path must include a directory.");

        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullOutput)}.{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var stream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await writeBodyAsync(stream, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tempPath, fullOutput, overwrite: true);
        }
        catch
        {
            TryDeleteTempFile(tempPath);
            throw;
        }
    }

    private static void TryDeleteTempFile(string tempPath)
    {
        if (File.Exists(tempPath))
        {
            try
            {
                File.Delete(tempPath);
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    private static void CheckNotInside(string fullOutputPath, string? inputRoot, string rootLabel)
    {
        if (string.IsNullOrWhiteSpace(inputRoot))
        {
            return;
        }

        var fullRoot = Path.GetFullPath(inputRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootWithSep = fullRoot + Path.DirectorySeparatorChar;

        if (string.Equals(fullOutputPath, fullRoot, StringComparison.OrdinalIgnoreCase)
            || fullOutputPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Export target '{fullOutputPath}' must be outside the {rootLabel} ('{fullRoot}').");
        }
    }
}
