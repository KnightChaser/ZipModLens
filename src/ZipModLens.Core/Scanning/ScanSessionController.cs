using ZipModLens.Core.Domain;
using ZipModLens.Core.IO;

namespace ZipModLens.Core.Scanning;

/// <summary>
/// Delegate signature for executing a scan run (defaults to <see cref="ScanCoordinator.RunAsync"/>).
/// </summary>
public delegate Task<ScanSnapshot> ScanRunner(
    ScanScope scope,
    InputLimits limits,
    IProgress<ScanProgress>? progress,
    CancellationToken cancellationToken);

/// <summary>
/// Result returned by <see cref="ScanSessionController.StartScanAsync"/>.
/// </summary>
public sealed record ScanRunOutcome(
    long Sequence,
    ScanCompletionState State,
    ScanSnapshot? Snapshot,
    string? ErrorMessage);

/// <summary>
/// Manages asynchronous scan lifecycle, monotonic scan-ID stale-result rejection,
/// clean worker cancellation, immediate restart, and previous completed snapshot preservation.
/// </summary>
public sealed class ScanSessionController : IDisposable
{
    private readonly ScanRunner _runner;
    private readonly object _gate = new();
    private long _activeSequence;
    private CancellationTokenSource? _activeCts;
    private Task? _activeTask;

    public ScanSessionController(ScanRunner? runner = null)
    {
        _runner = runner ?? DefaultRunAsync;
    }

    private static Task<ScanSnapshot> DefaultRunAsync(
        ScanScope scope,
        InputLimits limits,
        IProgress<ScanProgress>? progress,
        CancellationToken ct) =>
        ScanCoordinator.RunAsync(scope, limits, progress, ct);

    public long ActiveSequence => Volatile.Read(ref _activeSequence);

    public ScanSnapshot? CurrentSnapshot { get; private set; }

    public ScanSnapshot? PreviousCompletedSnapshot { get; private set; }

    public ScanCompletionState? LastCompletionState { get; private set; }

    public bool IsScanning { get; private set; }

    /// <summary>
    /// Cancels any in-flight scan, awaits worker shutdown, and starts a new scan with a fresh monotonic sequence.
    /// Any late progress or results from superseded scans are discarded.
    /// </summary>
    public async Task<ScanRunOutcome> StartScanAsync(
        ScanScope scope,
        IProgress<ScanProgress>? progress = null,
        InputLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var activeLimits = limits ?? InputLimits.Default;
        activeLimits.Validate();

        long sequence;
        CancellationTokenSource? previousCts;
        Task? previousTask;
        var currentCts = new CancellationTokenSource();

        lock (_gate)
        {
            sequence = Interlocked.Increment(ref _activeSequence);
            previousCts = _activeCts;
            previousTask = _activeTask;
            _activeCts = currentCts;
            IsScanning = true;
        }

        if (previousCts is not null)
        {
            try
            {
                await previousCts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // Already disposed by completing worker.
            }
        }

        if (previousTask is not null)
        {
            try
            {
                await previousTask.ConfigureAwait(false);
            }
            catch
            {
                // Previous task cancellation/failure is expected on restart.
            }
        }

        // If another scan superseded this one while waiting for previous shutdown, exit cleanly.
        if (Volatile.Read(ref _activeSequence) != sequence)
        {
            currentCts.Dispose();
            return new ScanRunOutcome(sequence, ScanCompletionState.Cancelled, Snapshot: null, ErrorMessage: null);
        }

        var guardedProgress = progress is null
            ? null
            : new Progress<ScanProgress>(p =>
            {
                if (Volatile.Read(ref _activeSequence) == sequence)
                {
                    progress.Report(p);
                }
            });

        var workerTask = _runner(scope, activeLimits, guardedProgress, currentCts.Token);
        lock (_gate)
        {
            if (Volatile.Read(ref _activeSequence) == sequence)
            {
                _activeTask = workerTask;
            }
        }

        try
        {
            var snapshot = await workerTask.ConfigureAwait(false);

            lock (_gate)
            {
                if (Volatile.Read(ref _activeSequence) != sequence)
                {
                    return new ScanRunOutcome(sequence, ScanCompletionState.Cancelled, Snapshot: null, ErrorMessage: null);
                }

                CurrentSnapshot = snapshot;
                if (snapshot.CompletionState == ScanCompletionState.Completed)
                {
                    PreviousCompletedSnapshot = snapshot;
                }

                LastCompletionState = snapshot.CompletionState;
                IsScanning = false;
                return new ScanRunOutcome(sequence, snapshot.CompletionState, snapshot, ErrorMessage: null);
            }
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                if (Volatile.Read(ref _activeSequence) == sequence)
                {
                    LastCompletionState = ScanCompletionState.Cancelled;
                    IsScanning = false;
                }
            }

            return new ScanRunOutcome(sequence, ScanCompletionState.Cancelled, Snapshot: null, ErrorMessage: null);
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (Volatile.Read(ref _activeSequence) == sequence)
                {
                    LastCompletionState = ScanCompletionState.Partial;
                    IsScanning = false;
                }
            }

            return new ScanRunOutcome(sequence, ScanCompletionState.Partial, Snapshot: null, ErrorMessage: ex.Message);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeCts, currentCts))
                {
                    _activeCts = null;
                    _activeTask = null;
                }
            }

            currentCts.Dispose();
        }
    }

    /// <summary>
    /// Requests cancellation of the active scan and awaits worker shutdown.
    /// </summary>
    public async Task CancelAsync()
    {
        CancellationTokenSource? cts;
        Task? task;

        lock (_gate)
        {
            cts = _activeCts;
            task = _activeTask;
        }

        if (cts is not null)
        {
            try
            {
                await cts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }
        }

        if (task is not null)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch
            {
                // Expected on cancellation.
            }
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            cts = _activeCts;
            _activeCts = null;
            _activeTask = null;
        }

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            cts.Dispose();
        }
    }
}
