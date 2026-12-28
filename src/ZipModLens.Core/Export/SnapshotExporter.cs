using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ZipModLens.Core.Domain;

namespace ZipModLens.Core.Export;

/// <summary>
/// Exports an immutable <see cref="ScanSnapshot"/> to deterministic JSON (<c>schemaVersion = 1</c>)
/// or UTF-8 CSV with spreadsheet formula neutralization, writing atomically via temporary files
/// strictly outside the scanned input trees.
/// </summary>
public static class SnapshotExporter
{
    public const int JsonSchemaVersion = 1;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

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
    public static void ExportJson(ScanSnapshot snapshot, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        EnsureOutsideInputTrees(outputPath, snapshot.Scope);

        var payload = BuildJsonPayload(snapshot);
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
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        EnsureOutsideInputTrees(outputPath, snapshot.Scope);
        cancellationToken.ThrowIfCancellationRequested();

        var payload = BuildJsonPayload(snapshot);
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
    public static void ExportCsv(ScanSnapshot snapshot, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        EnsureOutsideInputTrees(outputPath, snapshot.Scope);

        WriteAtomicFile(outputPath, tempStream =>
        {
            using var writer = new StreamWriter(tempStream, Utf8NoBom, bufferSize: 65536, leaveOpen: true);
            WriteCsvRowsSync(writer, snapshot);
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
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        EnsureOutsideInputTrees(outputPath, snapshot.Scope);
        cancellationToken.ThrowIfCancellationRequested();

        await WriteAtomicFileAsync(
            outputPath,
            async (tempStream, ct) =>
            {
                await using var writer = new StreamWriter(tempStream, Utf8NoBom, bufferSize: 65536, leaveOpen: true);
                await WriteCsvRowsAsync(writer, snapshot, ct).ConfigureAwait(false);
                await writer.FlushAsync(ct).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static object BuildJsonPayload(ScanSnapshot snapshot) =>
        new
        {
            schemaVersion = JsonSchemaVersion,
            scanId = snapshot.ScanId,
            completedAtUtc = snapshot.CompletedAtUtc,
            completionState = snapshot.CompletionState,
            completeness = snapshot.Completeness,
            scope = snapshot.Scope,
            modFileCounts = snapshot.ModFileCounts,
            cardFileCounts = snapshot.CardFileCounts,
            modFiles = snapshot.ModFiles,
            cardFiles = snapshot.CardFiles,
            decisions = snapshot.Decisions,
            reverseIndex = snapshot.ReverseIndex,
            scanDiagnostics = snapshot.ScanDiagnostics
        };

    private static void WriteCsvRowsSync(TextWriter writer, ScanSnapshot snapshot)
    {
        var lineBuffer = new StringBuilder(256);
        writer.WriteLine("scanState,cardPath,modId,categoryNo,slot,property,outcome,providerPath,diagnosticCode");

        var scanState = snapshot.CompletionState.ToString();

        foreach (var d in snapshot.Decisions)
        {
            FormatCsvRow(
                lineBuffer,
                scanState,
                d.CardRelativePath,
                d.Reference.RawModId,
                d.Reference.CategoryNo.ToString(CultureInfo.InvariantCulture),
                d.Reference.Slot.ToString(CultureInfo.InvariantCulture),
                d.Reference.Property ?? string.Empty,
                d.Outcome.ToString(),
                string.Join("; ", d.EvidenceProviderPaths),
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
                failedCard.RelativePath,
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
                failedMod.RelativePath,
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
                incompleteMod.RelativePath,
                codes);
            writer.WriteLine(lineBuffer);
        }
    }

    private static async Task WriteCsvRowsAsync(StreamWriter writer, ScanSnapshot snapshot, CancellationToken cancellationToken)
    {
        var lineBuffer = new StringBuilder(256);
        await writer.WriteLineAsync("scanState,cardPath,modId,categoryNo,slot,property,outcome,providerPath,diagnosticCode".AsMemory(), cancellationToken).ConfigureAwait(false);

        var scanState = snapshot.CompletionState.ToString();

        foreach (var d in snapshot.Decisions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FormatCsvRow(
                lineBuffer,
                scanState,
                d.CardRelativePath,
                d.Reference.RawModId,
                d.Reference.CategoryNo.ToString(CultureInfo.InvariantCulture),
                d.Reference.Slot.ToString(CultureInfo.InvariantCulture),
                d.Reference.Property ?? string.Empty,
                d.Outcome.ToString(),
                string.Join("; ", d.EvidenceProviderPaths),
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
                failedCard.RelativePath,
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
                failedMod.RelativePath,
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
                incompleteMod.RelativePath,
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
