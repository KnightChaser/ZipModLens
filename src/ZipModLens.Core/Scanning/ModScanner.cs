using System.Collections.Immutable;
using ZipModLens.Core.Domain;
using ZipModLens.Core.IO;
using ZipModLens.Core.Readers;

namespace ZipModLens.Core.Scanning;

/// <summary>
/// Immutable index of all scanned mod providers grouped by case-sensitive ordinal GUID,
/// including duplicate providers, incompatible providers, and eligible migration hints.
/// </summary>
public sealed class ModInventory
{
    private readonly ImmutableDictionary<string, ImmutableArray<ModProvider>> _providersByGuid;
    private readonly ImmutableDictionary<string, ImmutableArray<(ModProvider Provider, MigrationHint Hint)>> _migrationsByOldGuid;

    public ModInventory(
        ImmutableArray<FileResult<ModProvider>> files,
        FileCounts counts,
        bool isProviderDiscoveryComplete,
        ImmutableArray<Diagnostic> discoveryDiagnostics)
    {
        Files = files;
        Counts = counts;
        IsProviderDiscoveryComplete = isProviderDiscoveryComplete;
        DiscoveryDiagnostics = discoveryDiagnostics;

        var providerGroups = new Dictionary<string, List<ModProvider>>(ModGuidRules.Comparer);
        var migrationGroups = new Dictionary<string, List<(ModProvider, MigrationHint)>>(ModGuidRules.Comparer);
        var incompleteResourceCoverageArchiveCount = 0;

        foreach (var file in files)
        {
            if (file.Status != FileResultStatus.Succeeded || file.Value is null)
            {
                continue;
            }

            var provider = file.Value;
            if (provider.Coverage.OverallState != CategoryCoverageState.Complete)
            {
                incompleteResourceCoverageArchiveCount++;
            }

            var guid = provider.Manifest.NormalizedGuid;
            if (!providerGroups.TryGetValue(guid, out var list))
            {
                list = [];
                providerGroups[guid] = list;
            }

            list.Add(provider);

            if (provider.IsEligibleForHs2)
            {
                foreach (var hint in provider.Manifest.MigrationHints)
                {
                    if (!migrationGroups.TryGetValue(hint.GuidOld, out var mList))
                    {
                        mList = [];
                        migrationGroups[hint.GuidOld] = mList;
                    }

                    mList.Add((provider, hint));
                }
            }
        }

        _providersByGuid = providerGroups.ToImmutableDictionary(
            static kv => kv.Key,
            static kv => kv.Value.ToImmutableArray(),
            ModGuidRules.Comparer);

        _migrationsByOldGuid = migrationGroups.ToImmutableDictionary(
            static kv => kv.Key,
            static kv => kv.Value.ToImmutableArray(),
            ModGuidRules.Comparer);

        IncompleteResourceCoverageArchiveCount = incompleteResourceCoverageArchiveCount;
        IsResourceCoverageComplete = isProviderDiscoveryComplete && incompleteResourceCoverageArchiveCount == 0;
    }

    public ImmutableArray<FileResult<ModProvider>> Files { get; }

    public FileCounts Counts { get; }

    /// <summary>
    /// <see langword="true"/> only when directory enumeration had no errors, no archive/manifest failed to parse,
    /// and scanning was not cancelled.
    /// </summary>
    public bool IsProviderDiscoveryComplete { get; }

    /// <summary>
    /// <see langword="true"/> only when provider discovery is complete and every succeeded provider
    /// has complete character CSV resource list coverage.
    /// </summary>
    public bool IsResourceCoverageComplete { get; }

    /// <summary>
    /// Number of succeeded mod archives whose character CSV resource list coverage is incomplete or unknown.
    /// </summary>
    public int IncompleteResourceCoverageArchiveCount { get; }

    public ImmutableArray<Diagnostic> DiscoveryDiagnostics { get; }

    public ImmutableArray<ModProvider> GetProviders(string normalizedGuid) =>
        _providersByGuid.TryGetValue(normalizedGuid, out var providers) ? providers : [];

    public ImmutableArray<(ModProvider Provider, MigrationHint Hint)> GetMigrationsForOldGuid(string normalizedOldGuid) =>
        _migrationsByOldGuid.TryGetValue(normalizedOldGuid, out var hints) ? hints : [];
}

/// <summary>
/// Scans a mod root directory for <c>.zipmod</c> archives in place and builds an immutable <see cref="ModInventory"/>.
/// </summary>
public static class ModScanner
{
    public static ModInventory ScanDirectory(
        string modsRoot,
        InputLimits? limits = null,
        IProgress<(int Processed, int Total)>? progress = null,
        CancellationToken cancellationToken = default) =>
        ScanDirectory(
            modsRoot,
            limits,
            progress,
            maxDegreeOfParallelism: null,
            globalConcurrencyGate: null,
            cancellationToken);

    public static ModInventory ScanDirectory(
        string modsRoot,
        InputLimits? limits,
        IProgress<(int Processed, int Total)>? progress,
        int? maxDegreeOfParallelism,
        SemaphoreSlim? globalConcurrencyGate = null,
        CancellationToken cancellationToken = default) =>
        ScanDirectoryCore(modsRoot, limits, progress, maxDegreeOfParallelism, globalConcurrencyGate, onEnterFile: null, onExitFile: null, cancellationToken);

    internal static ModInventory ScanDirectoryCore(
        string modsRoot,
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
        var effectiveDop = Math.Max(1, maxDegreeOfParallelism ?? ScanConcurrencyOptions.Default.MaxModConcurrency);

        var discovery = SafeDirectoryEnumerator.EnumerateFiles(
            modsRoot,
            static path => path.EndsWith(".zipmod", StringComparison.OrdinalIgnoreCase),
            cancellationToken);

        var total = discovery.Files.Length;
        var rawResults = new FileResult<ModProvider>[total];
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
                    rawResults[i] = ScanSingleArchive(file.FullPath, file.RelativePath, activeLimits, cancellationToken);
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

        // Detect duplicate eligible GUIDs across all succeeded providers.
        var eligibleCountsByGuid = new Dictionary<string, int>(ModGuidRules.Comparer);
        foreach (var result in rawResults)
        {
            if (result.Status == FileResultStatus.Succeeded && result.Value is { IsEligibleForHs2: true } provider)
            {
                var guid = provider.Manifest.NormalizedGuid;
                eligibleCountsByGuid[guid] = eligibleCountsByGuid.TryGetValue(guid, out var count) ? count + 1 : 1;
            }
        }

        var finalResults = ImmutableArray.CreateBuilder<FileResult<ModProvider>>(rawResults.Length);
        foreach (var result in rawResults)
        {
            if (result.Status == FileResultStatus.Succeeded
                && result.Value is { IsEligibleForHs2: true } provider
                && eligibleCountsByGuid[provider.Manifest.NormalizedGuid] > 1)
            {
                var duplicateDiag = new Diagnostic(
                    DiagnosticCode.DuplicateGuid,
                    DiagnosticSeverity.Warning,
                    provider.RelativePath,
                    DiagnosticStage.Manifest,
                    $"Multiple eligible HS2 providers declare GUID '{provider.Manifest.NormalizedGuid}'.");

                finalResults.Add(result with
                {
                    Value = provider with { IsDuplicateGuid = true },
                    Diagnostics = result.Diagnostics.Add(duplicateDiag)
                });
            }
            else
            {
                finalResults.Add(result);
            }
        }

        var counts = new FileCounts(
            Attempted: total,
            Succeeded: succeeded,
            Skipped: discovery.SkippedCount,
            Failed: failed);

        var isComplete = discovery.IsComplete && failed == 0 && discovery.SkippedCount == 0;
        return new ModInventory(finalResults.ToImmutable(), counts, isComplete, discovery.Diagnostics);
    }

    private static FileResult<ModProvider> ScanSingleArchive(
        string fullPath,
        string relativePath,
        InputLimits limits,
        CancellationToken cancellationToken)
    {
        var archiveResult = ZipModReader.ReadFile(fullPath, relativePath, limits, cancellationToken);
        if (!archiveResult.HasManifest)
        {
            return new FileResult<ModProvider>(
                relativePath,
                fullPath,
                FileResultStatus.Failed,
                Value: null,
                archiveResult.Diagnostics);
        }

        var manifestResult = ManifestReader.Read(archiveResult.ManifestBytes!, relativePath, limits, cancellationToken);
        if (!manifestResult.IsSuccess)
        {
            var combined = archiveResult.Diagnostics.AddRange(manifestResult.Diagnostics);
            return new FileResult<ModProvider>(
                relativePath,
                fullPath,
                FileResultStatus.Failed,
                Value: null,
                combined);
        }

        var listResult = ResourceListReader.ReadAll(
            archiveResult.CharacterCsvEntries,
            archiveResult.HasCsvReadFailure,
            relativePath,
            cancellationToken);

        var allDiagnostics = archiveResult.Diagnostics
            .AddRange(manifestResult.Diagnostics)
            .AddRange(listResult.Diagnostics);

        var provider = new ModProvider(
            RelativePath: relativePath,
            FullPath: fullPath,
            Manifest: manifestResult.Manifest!,
            Compatibility: manifestResult.Compatibility,
            ResourceKeys: listResult.ResourceKeys,
            Coverage: listResult.Coverage,
            IsDuplicateGuid: false);

        return new FileResult<ModProvider>(
            relativePath,
            fullPath,
            FileResultStatus.Succeeded,
            provider,
            allDiagnostics);
    }
}
