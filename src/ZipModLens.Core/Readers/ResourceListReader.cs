using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using ZipModLens.Core.Domain;

namespace ZipModLens.Core.Readers;

/// <summary>
/// Aggregated result of parsing character custom CSV list files from a zipmod archive.
/// </summary>
public sealed record ResourceListReadResult(
    ImmutableHashSet<ResourceKey> ResourceKeys,
    ListCoverage Coverage,
    ImmutableArray<Diagnostic> Diagnostics);

/// <summary>
/// Parses HS2/AI Sideloader character custom CSV files under <c>abdata/list/characustom/</c>
/// into <see cref="ResourceKey"/> entries with explicit per-category coverage tracking.
/// </summary>
public static class ResourceListReader
{
    /// <summary>
    /// Parses all selected character CSV entries from an archive and computes aggregate <see cref="ListCoverage"/>.
    /// </summary>
    public static ResourceListReadResult ReadAll(
        IEnumerable<ZipCsvEntry> entries,
        bool hasUpstreamCsvReadFailure,
        string archiveSourcePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(archiveSourcePath);

        var keys = ImmutableHashSet.CreateBuilder<ResourceKey>();
        var categoryStates = new Dictionary<int, CategoryCoverageState>();
        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        var overallIncomplete = hasUpstreamCsvReadFailure;
        var hasUnknownCategoryFailure = hasUpstreamCsvReadFailure;
        var applicableCsvCount = hasUpstreamCsvReadFailure ? 1 : 0;
        var failedCsvCount = hasUpstreamCsvReadFailure ? 1 : 0;

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            applicableCsvCount++;
            var entrySource = $"{archiveSourcePath}!/{entry.NormalizedPath}";

            if (!TryParseSingleCsv(entry.Bytes, entrySource, keys, categoryStates, diagnostics, out var unknownCategoryFailure, cancellationToken))
            {
                overallIncomplete = true;
                failedCsvCount++;
                if (unknownCategoryFailure)
                {
                    hasUnknownCategoryFailure = true;
                }
            }
        }

        var overallState = overallIncomplete
            ? CategoryCoverageState.Incomplete
            : CategoryCoverageState.Complete;

        var coverage = new ListCoverage(
            overallState,
            categoryStates.ToImmutableDictionary(),
            hasUnknownCategoryFailure,
            applicableCsvCount,
            failedCsvCount);
        return new ResourceListReadResult(keys.ToImmutable(), coverage, diagnostics.ToImmutable());
    }

    private static bool TryParseSingleCsv(
        byte[] csvBytes,
        string entrySource,
        ImmutableHashSet<ResourceKey>.Builder keys,
        Dictionary<int, CategoryCoverageState> categoryStates,
        ImmutableArray<Diagnostic>.Builder diagnostics,
        out bool unknownCategoryFailure,
        CancellationToken cancellationToken)
    {
        unknownCategoryFailure = false;
        using var ms = new MemoryStream(csvBytes, writable: false);
        using var reader = new StreamReader(ms, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        var row1 = reader.ReadLine();
        var row2 = reader.ReadLine();
        var row3 = reader.ReadLine();
        var row4 = reader.ReadLine();

        if (row1 is null || row2 is null || row3 is null || row4 is null)
        {
            unknownCategoryFailure = true;
            diagnostics.Add(new Diagnostic(
                DiagnosticCode.UnexpectedCsvLayout,
                DiagnosticSeverity.Error,
                entrySource,
                DiagnosticStage.CsvList,
                "Character CSV has fewer than the required 4 header rows."));
            return false;
        }

        var categoryRaw = row1.Split(',')[0].Trim();
        if (!int.TryParse(categoryRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var categoryNo))
        {
            unknownCategoryFailure = true;
            diagnostics.Add(new Diagnostic(
                DiagnosticCode.UnexpectedCsvLayout,
                DiagnosticSeverity.Error,
                entrySource,
                DiagnosticStage.CsvList,
                $"Character CSV row 1 does not start with a valid integer CategoryNo ('{categoryRaw}')."));
            return false;
        }

        if (!TrySplitCsvLine(row4.Trim(), out var headerFields, out _))
        {
            MarkCategoryIncomplete(categoryStates, categoryNo);
            diagnostics.Add(new Diagnostic(
                DiagnosticCode.UnexpectedCsvLayout,
                DiagnosticSeverity.Error,
                entrySource,
                DiagnosticStage.CsvList,
                "Character CSV header row 4 has malformed quoting."));
            return false;
        }

        var idColumnIndex = -1;
        for (var i = 0; i < headerFields.Count; i++)
        {
            if (string.Equals(headerFields[i].Trim(), "ID", StringComparison.Ordinal))
            {
                idColumnIndex = i;
                break;
            }
        }

        if (idColumnIndex != 0)
        {
            MarkCategoryIncomplete(categoryStates, categoryNo);
            diagnostics.Add(new Diagnostic(
                DiagnosticCode.UnexpectedCsvLayout,
                DiagnosticSeverity.Error,
                entrySource,
                DiagnosticStage.CsvList,
                idColumnIndex < 0
                    ? "Character CSV header row 4 is missing the required 'ID' column."
                    : $"Character CSV 'ID' column is at index {idColumnIndex} instead of expected index 0."));
            return false;
        }

        var csvComplete = true;
        var quotedWarningEmitted = false;
        var lineNumber = 4;

        while (!reader.EndOfStream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rawLine = reader.ReadLine();
            lineNumber++;
            if (rawLine is null)
            {
                break;
            }

            var trimmed = rawLine.Trim();
            var firstComma = trimmed.IndexOf(',');
            if (firstComma < 0)
            {
                // Matches upstream Lists.LoadCSV stop condition.
                break;
            }

            // Fast zero-allocation path for standard unquoted HS2 CSV rows.
            if (!trimmed.Contains('"', StringComparison.Ordinal))
            {
                var idSpan = trimmed.AsSpan(0, firstComma).Trim();
                if (!int.TryParse(idSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fastSlot))
                {
                    csvComplete = false;
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCode.MalformedCsvRow,
                        DiagnosticSeverity.Error,
                        entrySource,
                        DiagnosticStage.CsvList,
                        $"Row at line {lineNumber} is missing a valid integer ID."));
                    continue;
                }

                keys.Add(new ResourceKey(categoryNo, fastSlot));
                continue;
            }

            if (!TrySplitCsvLine(trimmed, out var fields, out var hasQuotedComma))
            {
                csvComplete = false;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCode.MalformedCsvRow,
                    DiagnosticSeverity.Error,
                    entrySource,
                    DiagnosticStage.CsvList,
                    $"Malformed quoted CSV row at line {lineNumber}."));
                continue;
            }

            if (hasQuotedComma && !quotedWarningEmitted)
            {
                quotedWarningEmitted = true;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCode.QuotedCsvFieldWarning,
                    DiagnosticSeverity.Warning,
                    entrySource,
                    DiagnosticStage.CsvList,
                    $"Line {lineNumber} contains a quoted field with an embedded comma; upstream Sideloader uses naive Split(',')."));
            }

            if (fields.Count <= idColumnIndex
                || !int.TryParse(fields[idColumnIndex].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var slot))
            {
                csvComplete = false;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCode.MalformedCsvRow,
                    DiagnosticSeverity.Error,
                    entrySource,
                    DiagnosticStage.CsvList,
                    $"Row at line {lineNumber} is missing a valid integer ID."));
                continue;
            }

            keys.Add(new ResourceKey(categoryNo, slot));
        }

        if (csvComplete)
        {
            if (!categoryStates.ContainsKey(categoryNo))
            {
                categoryStates[categoryNo] = CategoryCoverageState.Complete;
            }
        }
        else
        {
            MarkCategoryIncomplete(categoryStates, categoryNo);
        }

        return csvComplete;
    }

    private static void MarkCategoryIncomplete(Dictionary<int, CategoryCoverageState> categoryStates, int categoryNo)
    {
        categoryStates[categoryNo] = CategoryCoverageState.Incomplete;
    }

    private static bool TrySplitCsvLine(string line, out List<string> fields, out bool hasQuotedComma)
    {
        fields = [];
        hasQuotedComma = false;

        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];

            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    if (ch == ',')
                    {
                        hasQuotedComma = true;
                    }

                    current.Append(ch);
                }
            }
            else
            {
                if (ch == ',')
                {
                    fields.Add(current.ToString());
                    current.Clear();
                }
                else if (ch == '"' && current.Length == 0)
                {
                    inQuotes = true;
                }
                else
                {
                    current.Append(ch);
                }
            }
        }

        if (inQuotes)
        {
            return false;
        }

        fields.Add(current.ToString());
        return true;
    }
}
