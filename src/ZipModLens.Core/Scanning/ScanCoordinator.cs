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
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var activeLimits = limits ?? InputLimits.Default;
        activeLimits.Validate();

        var scanId = Guid.NewGuid();

        return Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var modsDone = 0;
            var modsTotal = 0;
            var cardsDone = 0;
            var cardsTotal = 0;

            void ReportCombinedProgress()
            {
                if (progress is null)
                {
                    return;
                }

                var mDone = Volatile.Read(ref modsDone);
                var mTot = Volatile.Read(ref modsTotal);
                var cDone = Volatile.Read(ref cardsDone);
                var cTot = Volatile.Read(ref cardsTotal);
                progress.Report(new ScanProgress(
                    scanId,
                    $"Scanning mods ({mDone}/{mTot}) & cards ({cDone}/{cTot})",
                    mDone + cDone,
                    mTot + cTot));
            }

            progress?.Report(new ScanProgress(scanId, "Discovering mods & cards", 0, 0));

            var modProgress = progress is null
                ? null
                : new DirectProgress<(int Processed, int Total)>(p =>
                {
                    Volatile.Write(ref modsDone, p.Processed);
                    Volatile.Write(ref modsTotal, p.Total);
                    ReportCombinedProgress();
                });

            var cardProgress = progress is null
                ? null
                : new DirectProgress<(int Processed, int Total)>(p =>
                {
                    Volatile.Write(ref cardsDone, p.Processed);
                    Volatile.Write(ref cardsTotal, p.Total);
                    ReportCombinedProgress();
                });

            var modTask = Task.Run(
                () => ModScanner.ScanDirectory(scope.ModsRoot, activeLimits, modProgress, cancellationToken),
                cancellationToken);
            var cardTask = Task.Run(
                () => CardScanner.ScanDirectory(scope.CardsRoot, activeLimits, cardProgress, cancellationToken),
                cancellationToken);

            await Task.WhenAll(modTask, cardTask).ConfigureAwait(false);
            var inventory = modTask.Result;
            var cardScan = cardTask.Result;

            cancellationToken.ThrowIfCancellationRequested();

            progress?.Report(new ScanProgress(scanId, "Resolving dependencies", 0, cardScan.Files.Length));
            var decisions = DependencyResolver.ResolveAll(inventory, cardScan.Files, cancellationToken);
            var reverseIndex = ReverseLookupBuilder.Build(decisions);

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
        }, cancellationToken);
    }

    private sealed class DirectProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
