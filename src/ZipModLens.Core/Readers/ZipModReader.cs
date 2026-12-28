using System.Collections.Immutable;
using System.IO.Compression;
using ZipModLens.Core.Domain;
using ZipModLens.Core.IO;

namespace ZipModLens.Core.Readers;

/// <summary>
/// Raw bytes of a selected character custom CSV entry read from a zipmod archive.
/// </summary>
public sealed record ZipCsvEntry(string NormalizedPath, byte[] Bytes);

/// <summary>
/// Result of inspecting a zipmod archive and reading its selected entries without extraction.
/// </summary>
public sealed record ZipModReadResult(
    byte[]? ManifestBytes,
    ImmutableArray<ZipCsvEntry> CharacterCsvEntries,
    bool HasCsvReadFailure,
    ImmutableArray<Diagnostic> Diagnostics)
{
    public bool HasManifest => ManifestBytes is not null;
}

/// <summary>
/// Reads selected entries (<c>manifest.xml</c> and <c>abdata/list/characustom/*.csv</c>)
/// directly from a zipmod ZIP stream without extracting files to disk.
/// </summary>
public static class ZipModReader
{
    private const string ManifestFileName = "manifest.xml";
    private const string CharaCustomPrefix = "abdata/list/characustom/";

    /// <summary>
    /// Opens a zipmod file in read-only mode and reads selected entries under <paramref name="limits"/>.
    /// </summary>
    public static ZipModReadResult ReadFile(
        string fullPath,
        string sourcePath,
        InputLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        ArgumentNullException.ThrowIfNull(sourcePath);

        try
        {
            using var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 65536,
                FileOptions.RandomAccess);

            return ReadStream(stream, sourcePath, limits, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            return Failed(new Diagnostic(
                DiagnosticCode.AccessDenied,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.Archive,
                $"Access denied while opening archive: {ex.Message}"));
        }
        catch (IOException ex)
        {
            return Failed(new Diagnostic(
                DiagnosticCode.IoError,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.Archive,
                $"I/O error while opening archive: {ex.Message}"));
        }
    }

    /// <summary>
    /// Reads selected entries from an open ZIP <paramref name="stream"/> without closing it.
    /// </summary>
    public static ZipModReadResult ReadStream(
        Stream stream,
        string sourcePath,
        InputLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(sourcePath);

        var activeLimits = limits ?? InputLimits.Default;
        activeLimits.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        var csvEntries = ImmutableArray.CreateBuilder<ZipCsvEntry>();
        var hasCsvReadFailure = false;

        try
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

            if (archive.Entries.Count > activeLimits.MaxZipEntries)
            {
                return Failed(new Diagnostic(
                    DiagnosticCode.CollectionLimitExceeded,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.Archive,
                    $"Archive entry count ({archive.Entries.Count}) exceeds the limit of {activeLimits.MaxZipEntries}."));
            }

            ZipArchiveEntry? manifestEntry = null;
            var manifestMatchCount = 0;
            var selectedCsvArchiveEntries = new List<(string NormalizedPath, ZipArchiveEntry Entry)>();

            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var normalizedPath = NormalizeEntryPath(entry.FullName);
                if (normalizedPath.Length == 0 || normalizedPath.EndsWith('/'))
                {
                    continue;
                }

                if (string.Equals(normalizedPath, ManifestFileName, StringComparison.OrdinalIgnoreCase))
                {
                    manifestMatchCount++;
                    manifestEntry = entry;
                    continue;
                }

                if (normalizedPath.StartsWith(CharaCustomPrefix, StringComparison.OrdinalIgnoreCase)
                    && normalizedPath.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                {
                    selectedCsvArchiveEntries.Add((normalizedPath, entry));
                }
            }

            if (manifestMatchCount == 0)
            {
                return Failed(new Diagnostic(
                    DiagnosticCode.MissingManifest,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.Archive,
                    "Archive does not contain a root manifest.xml entry."));
            }

            if (manifestMatchCount > 1)
            {
                return Failed(new Diagnostic(
                    DiagnosticCode.AmbiguousManifest,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.Archive,
                    $"Archive contains {manifestMatchCount} root manifest.xml entries."));
            }

            byte[] manifestBytes;
            try
            {
                using var manifestStream = manifestEntry!.Open();
                manifestBytes = BoundedStreamReader.ReadToArrayBounded(
                    manifestStream,
                    activeLimits.MaxManifestBytes,
                    DiagnosticStage.Archive,
                    sourcePath,
                    cancellationToken);
            }
            catch (BoundedInputException ex)
            {
                return Failed(ex.ToDiagnostic());
            }
            catch (InvalidDataException ex)
            {
                return Failed(new Diagnostic(
                    DiagnosticCode.InvalidArchive,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.Archive,
                    $"Failed to decompress manifest.xml: {ex.Message}"));
            }
            catch (NotSupportedException ex)
            {
                return Failed(new Diagnostic(
                    DiagnosticCode.UnsupportedFormat,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.Archive,
                    $"Unsupported ZIP entry format for manifest.xml: {ex.Message}"));
            }

            selectedCsvArchiveEntries.Sort(static (a, b) =>
                StringComparer.OrdinalIgnoreCase.Compare(a.NormalizedPath, b.NormalizedPath));

            foreach (var (normalizedPath, csvEntry) in selectedCsvArchiveEntries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    using var csvStream = csvEntry.Open();
                    var bytes = BoundedStreamReader.ReadToArrayBounded(
                        csvStream,
                        activeLimits.MaxCsvEntryBytes,
                        DiagnosticStage.CsvList,
                        $"{sourcePath}!/{normalizedPath}",
                        cancellationToken);
                    csvEntries.Add(new ZipCsvEntry(normalizedPath, bytes));
                }
                catch (BoundedInputException ex)
                {
                    hasCsvReadFailure = true;
                    diagnostics.Add(ex.ToDiagnostic());
                }
                catch (InvalidDataException ex)
                {
                    hasCsvReadFailure = true;
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCode.InvalidArchive,
                        DiagnosticSeverity.Error,
                        $"{sourcePath}!/{normalizedPath}",
                        DiagnosticStage.CsvList,
                        $"Failed to decompress CSV entry '{normalizedPath}': {ex.Message}"));
                }
                catch (NotSupportedException ex)
                {
                    hasCsvReadFailure = true;
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCode.UnsupportedFormat,
                        DiagnosticSeverity.Error,
                        $"{sourcePath}!/{normalizedPath}",
                        DiagnosticStage.CsvList,
                        $"Unsupported ZIP entry format for CSV '{normalizedPath}': {ex.Message}"));
                }
            }

            return new ZipModReadResult(
                manifestBytes,
                csvEntries.ToImmutable(),
                hasCsvReadFailure,
                diagnostics.ToImmutable());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            return Failed(new Diagnostic(
                DiagnosticCode.InvalidArchive,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.Archive,
                $"Archive is corrupt or not a valid ZIP file: {ex.Message}"));
        }
        catch (NotSupportedException ex)
        {
            return Failed(new Diagnostic(
                DiagnosticCode.UnsupportedFormat,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.Archive,
                $"Archive uses an unsupported ZIP feature: {ex.Message}"));
        }
        catch (IOException ex)
        {
            return Failed(new Diagnostic(
                DiagnosticCode.IoError,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.Archive,
                $"I/O error while reading archive: {ex.Message}"));
        }
    }

    internal static string NormalizeEntryPath(string rawEntryName) =>
        rawEntryName.Contains('\\', StringComparison.Ordinal)
            ? rawEntryName.Replace('\\', '/')
            : rawEntryName;

    private static ZipModReadResult Failed(Diagnostic diagnostic) =>
        new(
            ManifestBytes: null,
            CharacterCsvEntries: [],
            HasCsvReadFailure: false,
            Diagnostics: [diagnostic]);
}
