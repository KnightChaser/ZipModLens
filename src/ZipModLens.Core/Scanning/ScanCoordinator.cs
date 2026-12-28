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

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            progress?.Report(new ScanProgress(scanId, "Scanning mods", 0, 0));
            var modProgress = progress is null
                ? null
                : new Progress<(int Processed, int Total)>(p =>
                    progress.Report(new ScanProgress(scanId, "Scanning mods", p.Processed, p.Total)));

            var inventory = ModScanner.ScanDirectory(scope.ModsRoot, activeLimits, modProgress, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            progress?.Report(new ScanProgress(scanId, "Scanning cards", 0, 0));
            var cardProgress = progress is null
                ? null
                : new Progress<(int Processed, int Total)>(p =>
                    progress.Report(new ScanProgress(scanId, "Scanning cards", p.Processed, p.Total)));

            var cardScan = CardScanner.ScanDirectory(scope.CardsRoot, activeLimits, cardProgress, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            progress?.Report(new ScanProgress(scanId, "Resolving dependencies", 0, cardScan.Files.Length));
            var decisions = DependencyResolver.ResolveAll(inventory, cardScan.Files, cancellationToken);
            var reverseIndex = ReverseLookupBuilder.Build(decisions);

            var scanDiagnostics = inventory.DiscoveryDiagnostics.AddRange(cardScan.DiscoveryDiagnostics);
            var isFullyComplete = inventory.IsProviderDiscoveryComplete
                && cardScan.IsDiscoveryComplete
                && cardScan.Counts.Failed == 0;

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
                ScanDiagnostics: scanDiagnostics);
        }, cancellationToken);
    }
}
