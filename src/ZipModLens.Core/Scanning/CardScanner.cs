using System.Collections.Immutable;
using ZipModLens.Core.Domain;
using ZipModLens.Core.IO;
using ZipModLens.Core.Readers;

namespace ZipModLens.Core.Scanning;

/// <summary>
/// Immutable result of scanning a character card directory for HS2/AI <c>.png</c> cards.
/// </summary>
public sealed record CardScanResult(
    ImmutableArray<FileResult<CardDocument>> Files,
    FileCounts Counts,
    bool IsDiscoveryComplete,
    ImmutableArray<Diagnostic> DiscoveryDiagnostics);

/// <summary>
/// Scans a character card root directory for <c>.png</c> files in place,
/// distinguishing failed cards, <c>NoUarData</c>, empty UAR arrays, complete cards, and partial cards with malformed records.
/// </summary>
public static class CardScanner
{
    public static CardScanResult ScanDirectory(
        string cardsRoot,
        InputLimits? limits = null,
        IProgress<(int Processed, int Total)>? progress = null,
        CancellationToken cancellationToken = default) =>
        ScanDirectory(
            cardsRoot,
            limits,
            progress,
            maxDegreeOfParallelism: null,
            globalConcurrencyGate: null,
            cancellationToken);

    public static CardScanResult ScanDirectory(
        string cardsRoot,
        InputLimits? limits,
        IProgress<(int Processed, int Total)>? progress,
        int? maxDegreeOfParallelism,
        SemaphoreSlim? globalConcurrencyGate = null,
        CancellationToken cancellationToken = default) =>
        ScanDirectoryCore(cardsRoot, limits, progress, maxDegreeOfParallelism, globalConcurrencyGate, onEnterFile: null, onExitFile: null, cancellationToken);

    internal static CardScanResult ScanDirectoryCore(
        string cardsRoot,
        InputLimits? limits,
        IProgress<(int Processed, int Total)>? progress,
        int? maxDegreeOfParallelism,
        SemaphoreSlim? globalConcurrencyGate,
        Action? onEnterFile,
        Action? onExitFile,
        CancellationToken cancellationToken)
    {
        var activeLimits = limits ?? InputLimits.Default;
        activeLimits.Validate();
        var effectiveDop = Math.Max(1, maxDegreeOfParallelism ?? ScanConcurrencyOptions.Default.MaxCardConcurrency);

        var discovery = SafeDirectoryEnumerator.EnumerateFiles(
            cardsRoot,
            static path => path.EndsWith(".png", StringComparison.OrdinalIgnoreCase),
            cancellationToken);

        var total = discovery.Files.Length;
        var rawResults = new FileResult<CardDocument>[total];
        var processed = 0;
        var progressGate = new object();
        var lastReportedDone = -1;
        long lastReportTick = 0;

        void ReportSerialized(int currentDone, bool force)
        {
            if (progress is null)
            {
                return;
            }

            if (!force)
            {
                var now = Environment.TickCount64;
                var prev = Volatile.Read(ref lastReportTick);
                if (now - prev < 50 || Interlocked.CompareExchange(ref lastReportTick, now, prev) != prev)
                {
                    return;
                }
            }

            lock (progressGate)
            {
                var actual = Math.Max(Volatile.Read(ref processed), currentDone);
                if (!force && actual <= lastReportedDone)
                {
                    return;
                }

                if (actual < lastReportedDone)
                {
                    actual = lastReportedDone;
                }

                lastReportedDone = actual;
                progress.Report((actual, total));
            }
        }

        ReportSerialized(0, force: true);

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = effectiveDop,
            CancellationToken = cancellationToken
        };

        Parallel.For(0, total, parallelOptions, i =>
        {
            var file = discovery.Files[i];
            if (globalConcurrencyGate is not null)
            {
                globalConcurrencyGate.Wait(cancellationToken);
            }

            try
            {
                onEnterFile?.Invoke();
                try
                {
                    rawResults[i] = ScanSingleCard(file.FullPath, file.RelativePath, activeLimits, cancellationToken);
                }
                finally
                {
                    onExitFile?.Invoke();
                }
            }
            finally
            {
                globalConcurrencyGate?.Release();
            }

            var done = Interlocked.Increment(ref processed);
            ReportSerialized(done, force: done == total);
        });

        ReportSerialized(total, force: true);

        var succeeded = 0;
        var failed = 0;
        foreach (var result in rawResults)
        {
            if (result.Status == FileResultStatus.Succeeded)
            {
                succeeded++;
            }
            else if (result.Status == FileResultStatus.Failed)
            {
                failed++;
            }
        }

        var counts = new FileCounts(
            Attempted: total,
            Succeeded: succeeded,
            Skipped: discovery.SkippedCount,
            Failed: failed);

        return new CardScanResult(
            Files: [.. rawResults],
            Counts: counts,
            IsDiscoveryComplete: discovery.IsComplete && discovery.SkippedCount == 0,
            DiscoveryDiagnostics: discovery.Diagnostics);
    }

    public static FileResult<CardDocument> ScanSingleCard(
        string fullPath,
        string relativePath,
        InputLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        var activeLimits = limits ?? InputLimits.Default;
        activeLimits.Validate();

        try
        {
            using var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 65536,
                FileOptions.RandomAccess);

            return ScanStream(stream, fullPath, relativePath, activeLimits, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            return Failed(
                relativePath,
                fullPath,
                [
                    new Diagnostic(
                        DiagnosticCode.AccessDenied,
                        DiagnosticSeverity.Error,
                        relativePath,
                        DiagnosticStage.Png,
                        $"Access denied while opening card file: {ex.Message}")
                ]);
        }
        catch (IOException ex)
        {
            return Failed(
                relativePath,
                fullPath,
                [
                    new Diagnostic(
                        DiagnosticCode.IoError,
                        DiagnosticSeverity.Error,
                        relativePath,
                        DiagnosticStage.Png,
                        $"I/O error while opening card file: {ex.Message}")
                ]);
        }
    }

    public static FileResult<CardDocument> ScanStream(
        Stream stream,
        string fullPath,
        string relativePath,
        InputLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        var activeLimits = limits ?? InputLimits.Default;
        activeLimits.Validate();

        var envelopeResult = HS2CardReader.ReadStream(stream, relativePath, activeLimits, cancellationToken);
        if (!envelopeResult.IsSuccess)
        {
            return Failed(relativePath, fullPath, envelopeResult.Diagnostics);
        }

        var envelope = envelopeResult.Envelope!;
        var extResult = ExtendedSaveReader.ReadKkex(envelope.KkexBytes, relativePath, activeLimits, cancellationToken);
        var combinedAfterExt = envelopeResult.Diagnostics.AddRange(extResult.Diagnostics);

        if (!extResult.IsSuccess)
        {
            return Failed(relativePath, fullPath, combinedAfterExt);
        }

        var uarResult = UarReader.ReadRecords(extResult.RawInfoRecords, relativePath, activeLimits, cancellationToken);
        var allDiagnostics = combinedAfterExt.AddRange(uarResult.Diagnostics);

        var card = new CardDocument(
            RelativePath: relativePath,
            FullPath: fullPath,
            Marker: envelope.Marker,
            LoadVersion: envelope.LoadVersion,
            OriginEvidence: envelope.OriginEvidence,
            UarPresence: extResult.UarPresence,
            References: uarResult.References,
            IsComplete: uarResult.IsComplete);

        var status = uarResult.IsComplete ? FileResultStatus.Succeeded : FileResultStatus.Failed;
        return new FileResult<CardDocument>(relativePath, fullPath, status, card, allDiagnostics);
    }

    private static FileResult<CardDocument> Failed(
        string relativePath,
        string fullPath,
        ImmutableArray<Diagnostic> diagnostics) =>
        new(relativePath, fullPath, FileResultStatus.Failed, Value: null, diagnostics);
}
