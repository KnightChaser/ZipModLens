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
    /// preserving raw string values without CSV formula escaping.
    /// </summary>
    public static void ExportJson(ScanSnapshot snapshot, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        EnsureOutsideInputTrees(outputPath, snapshot.Scope);

        var payload = new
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

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        WriteAtomicUtf8(outputPath, json);
    }

    /// <summary>
    /// Exports <paramref name="snapshot"/> as deterministic UTF-8 CSV with quoted fields,
    /// one row per reference plus diagnostic-only rows for failed files, and neutralized formula prefixes.
    /// </summary>
    public static void ExportCsv(ScanSnapshot snapshot, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        EnsureOutsideInputTrees(outputPath, snapshot.Scope);

        var sb = new StringBuilder();
        sb.AppendLine("scanState,cardPath,modId,categoryNo,slot,property,outcome,providerPath,diagnosticCode");

        var scanState = snapshot.CompletionState.ToString();

        // 1. One row per reference decision (already deterministically sorted)
        foreach (var d in snapshot.Decisions)
        {
            var providerPath = string.Join("; ", d.EvidenceProviderPaths);
            var diagnosticCode = string.Join("; ", d.DiagnosticCodes);

            AppendCsvRow(
                sb,
                scanState,
                d.CardRelativePath,
                d.Reference.RawModId,
                d.Reference.CategoryNo.ToString(CultureInfo.InvariantCulture),
                d.Reference.Slot.ToString(CultureInfo.InvariantCulture),
                d.Reference.Property ?? string.Empty,
                d.Outcome.ToString(),
                providerPath,
                diagnosticCode);
        }

        // 2. Diagnostic-only rows for failed card files (sorted deterministically)
        foreach (var failedCard in snapshot.CardFiles
            .Where(static f => f.Status == FileResultStatus.Failed)
            .OrderBy(static f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static f => f.RelativePath, StringComparer.Ordinal))
        {
            var codes = string.Join("; ", failedCard.Diagnostics.Select(static d => d.Code.ToString()).Distinct());
            AppendCsvRow(
                sb,
                scanState,
                failedCard.RelativePath,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                "CardFailed",
                string.Empty,
                codes);
        }

        // 3. Diagnostic-only rows for failed mod files (sorted deterministically)
        foreach (var failedMod in snapshot.ModFiles
            .Where(static f => f.Status == FileResultStatus.Failed)
            .OrderBy(static f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static f => f.RelativePath, StringComparer.Ordinal))
        {
            var codes = string.Join("; ", failedMod.Diagnostics.Select(static d => d.Code.ToString()).Distinct());
            AppendCsvRow(
                sb,
                scanState,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                "ModFailed",
                failedMod.RelativePath,
                codes);
        }

        // 4. Diagnostic-only rows for succeeded mods with incomplete resource list coverage (sorted deterministically)
        foreach (var incompleteMod in snapshot.ModFiles
            .Where(static f => f.Status == FileResultStatus.Succeeded && f.Value is { Coverage.OverallState: not CategoryCoverageState.Complete })
            .OrderBy(static f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static f => f.RelativePath, StringComparer.Ordinal))
        {
            var codes = string.Join("; ", incompleteMod.Diagnostics
                .Select(static d => d.Code.ToString())
                .Append(nameof(DiagnosticCode.IncompleteListCoverage))
                .Distinct());
            AppendCsvRow(
                sb,
                scanState,
                string.Empty,
                incompleteMod.Value!.Manifest.RawGuid,
                string.Empty,
                string.Empty,
                string.Empty,
                "ModIncompleteCoverage",
                incompleteMod.RelativePath,
                codes);
        }

        WriteAtomicUtf8(outputPath, sb.ToString());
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

    private static void AppendCsvRow(StringBuilder sb, params string[] fields)
    {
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

        sb.AppendLine();
    }

    private static void WriteAtomicUtf8(string outputPath, string content)
    {
        var fullOutput = Path.GetFullPath(outputPath);
        var directory = Path.GetDirectoryName(fullOutput)
            ?? throw new InvalidOperationException("Export path must include a directory.");

        Directory.CreateDirectory(directory);
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullOutput)}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(tempPath, content, Utf8NoBom);
            File.Move(tempPath, fullOutput, overwrite: true);
        }
        catch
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

            throw;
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
