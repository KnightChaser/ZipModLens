using System.Collections.Immutable;
using ZipModLens.Core.Domain;
using ZipModLens.Core.IO;
using ZipModLens.Core.Resolution;

namespace ZipModLens.Core.Scanning;

/// <summary>
/// Progress report emitted during an asynchronous scan run.
/// </summary>
public sealed record ScanProgress(
    Guid ScanId,
    string Phase,
    int Processed,
    int Total);

/// <summary>
/// Orchestrates end-to-end offline mod discovery, card parsing, dependency resolution,
/// and reverse lookup indexing, publishing an immutable <see cref="ScanSnapshot"/>.
/// </summary>
public static class ScanCoordinator
{
    /// <summary>
    /// Creates a <see cref="ScanScope"/> from an HS2 DX game root using default <c>mods</c> and <c>UserData/chara</c> paths.
    /// </summary>
    public static ScanScope CreateScopeFromGameRoot(string gameRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameRoot);
        var fullRoot = Path.GetFullPath(gameRoot);
        return new ScanScope(
            GameRoot: fullRoot,
            ModsRoot: Path.Combine(fullRoot, "mods"),
            CardsRoot: Path.Combine(fullRoot, "UserData", "chara"));
    }

    /// <summary>
    /// Runs a full read-only scan asynchronously and returns an immutable <see cref="ScanSnapshot"/>.
    /// </summary>
    public static Task<ScanSnapshot> RunAsync(
        ScanScope scope,
        InputLimits? limits = null,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        RunAsync(scope, limits, concurrency: null, progress, cancellationToken);

    /// <summary>
    /// Runs a full read-only scan asynchronously with explicit bounded concurrency controls
    /// and returns an immutable <see cref="ScanSnapshot"/>.
    /// </summary>
    public static Task<ScanSnapshot> RunAsync(
        ScanScope scope,
        InputLimits? limits,
        ScanConcurrencyOptions? concurrency,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        RunCoreAsync(scope, limits, concurrency, progress, onEnterMod: null, onExitMod: null, onEnterCard: null, onExitCard: null, cancellationToken);

    internal static Task<ScanSnapshot> RunCoreAsync(
        ScanScope scope,
        InputLimits? limits,
        ScanConcurrencyOptions? concurrency,
        IProgress<ScanProgress>? progress,
        Action? onEnterMod,
        Action? onExitMod,
        Action? onEnterCard,
        Action? onExitCard,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var activeLimits = limits ?? InputLimits.Default;
        activeLimits.Validate();

        var activeConcurrency = concurrency ?? ScanConcurrencyOptions.Default;
        activeConcurrency.Validate();

        var scanId = Guid.NewGuid();

        return Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var publisher = new ScanProgressPublisher(scanId, progress);
            using var cancelReg = cancellationToken.Register(publisher.Stop);
            using var globalGate = new SemaphoreSlim(activeConcurrency.MaxTotalConcurrency, activeConcurrency.MaxTotalConcurrency);
            var modDop = Math.Min(activeConcurrency.MaxModConcurrency, activeConcurrency.MaxTotalConcurrency);
            var cardDop = Math.Min(activeConcurrency.MaxCardConcurrency, activeConcurrency.MaxTotalConcurrency);

            try
            {
                publisher.ReportPhase("Discovering mods & cards", 0, 0);

                var modLastSeen = 0;
                var modTotalReported = 0;
                var modProgress = progress is null
                    ? null
                    : new DirectProgress<(int Processed, int Total)>(p =>
                    {
                        if (Interlocked.Exchange(ref modTotalReported, 1) == 0)
                        {
                            publisher.SetModTotal(p.Total);
                        }

                        var delta = p.Processed - Interlocked.Exchange(ref modLastSeen, p.Processed);
                        for (var k = 0; k < delta; k++)
                        {
                            publisher.IncrementModProcessed();
                        }
                    });

                var cardLastSeen = 0;
                var cardTotalReported = 0;
                var cardProgress = progress is null
                    ? null
                    : new DirectProgress<(int Processed, int Total)>(p =>
                    {
                        if (Interlocked.Exchange(ref cardTotalReported, 1) == 0)
                        {
                            publisher.SetCardTotal(p.Total);
                        }

                        var delta = p.Processed - Interlocked.Exchange(ref cardLastSeen, p.Processed);
                        for (var k = 0; k < delta; k++)
                        {
                            publisher.IncrementCardProcessed();
                        }
                    });

                ModInventory inventory;
                CardScanResult cardScan;

                if (activeConcurrency.SchedulingMode == ScanSchedulingMode.Sequential)
                {
                    inventory = ModScanner.ScanDirectoryCore(
                        scope.ModsRoot,
                        activeLimits,
                        modProgress,
                        modDop,
                        globalGate,
                        onEnterMod,
                        onExitMod,
                        cancellationToken);

                    cancellationToken.ThrowIfCancellationRequested();

                    cardScan = CardScanner.ScanDirectoryCore(
                        scope.CardsRoot,
                        activeLimits,
                        cardProgress,
                        cardDop,
                        globalGate,
                        onEnterCard,
                        onExitCard,
                        cancellationToken);
                }
                else
                {
                    var modTask = Task.Run(
                        () => ModScanner.ScanDirectoryCore(
                            scope.ModsRoot,
                            activeLimits,
                            modProgress,
                            modDop,
                            globalGate,
                            onEnterMod,
                            onExitMod,
                            cancellationToken),
                        cancellationToken);
                    var cardTask = Task.Run(
                        () => CardScanner.ScanDirectoryCore(
                            scope.CardsRoot,
                            activeLimits,
                            cardProgress,
                            cardDop,
                            globalGate,
                            onEnterCard,
                            onExitCard,
                            cancellationToken),
                        cancellationToken);

                    await Task.WhenAll(modTask, cardTask).ConfigureAwait(false);
                    inventory = modTask.Result;
                    cardScan = cardTask.Result;
                }

                cancellationToken.ThrowIfCancellationRequested();
                publisher.FlushScanningFinal();

                publisher.ReportPhase("Resolving dependencies", 0, cardScan.Files.Length);
                var decisions = DependencyResolver.ResolveAll(inventory, cardScan.Files, cancellationToken);
                var reverseIndex = ReverseLookupBuilder.Build(decisions);
                publisher.ReportPhase("Resolving dependencies", cardScan.Files.Length, cardScan.Files.Length);

                var scanDiagnostics = inventory.DiscoveryDiagnostics.AddRange(cardScan.DiscoveryDiagnostics);
                var completeness = new ScanCompleteness(
                    IsProviderDiscoveryComplete: inventory.IsProviderDiscoveryComplete,
                    IsResourceCoverageComplete: inventory.IsResourceCoverageComplete,
                    IsCardDiscoveryComplete: cardScan.IsDiscoveryComplete && cardScan.Counts.Failed == 0,
                    IncompleteResourceCoverageArchiveCount: inventory.IncompleteResourceCoverageArchiveCount);

                var isFullyComplete = completeness.IsProviderDiscoveryComplete
                    && completeness.IsResourceCoverageComplete
                    && completeness.IsCardDiscoveryComplete;

                var completionState = isFullyComplete
                    ? ScanCompletionState.Completed
                    : ScanCompletionState.Partial;

                return new ScanSnapshot(
                    ScanId: scanId,
                    CompletedAtUtc: DateTimeOffset.UtcNow,
                    Scope: scope,
                    CompletionState: completionState,
                    ModFileCounts: inventory.Counts,
                    CardFileCounts: cardScan.Counts,
                    ModFiles: inventory.Files,
                    CardFiles: cardScan.Files,
                    Decisions: decisions,
                    ReverseIndex: reverseIndex,
                    ScanDiagnostics: scanDiagnostics,
                    Completeness: completeness);
            }
            finally
            {
                publisher.Stop();
            }
        }, cancellationToken);
    }

    private sealed class DirectProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
