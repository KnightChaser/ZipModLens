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
    string? ErrorMessage,
    ScanSnapshot? DisplayedSnapshot = null);

/// <summary>
/// Manages asynchronous scan lifecycle, monotonic scan-ID stale-result rejection,
/// clean worker cancellation, serialized restart, and a single source of truth
/// (<see cref="DisplayedSnapshot"/>) for UI rendering and export.
/// </summary>
public sealed class ScanSessionController : IDisposable
{
    private readonly ScanRunner _runner;
    private readonly object _gate = new();
    private long _activeSequence;
    private CancellationTokenSource? _activeCts;
    private Task? _activeTask;
    private bool _disposed;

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

    /// <summary>
    /// Single source of truth for the snapshot currently displayed in the UI and targeted by exports.
    /// </summary>
    public ScanSnapshot? DisplayedSnapshot { get; private set; }

    /// <summary>
    /// Alias of <see cref="DisplayedSnapshot"/> preserved for backwards compatibility.
    /// </summary>
    public ScanSnapshot? CurrentSnapshot => DisplayedSnapshot;

    public ScanSnapshot? PreviousCompletedSnapshot { get; private set; }

    public ScanCompletionState? LastCompletionState { get; private set; }

    public bool IsScanning { get; private set; }

    /// <summary>
    /// Cancels any in-flight scan, awaits complete worker shutdown, and starts a new scan with a fresh monotonic sequence.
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
        var sessionDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            sequence = Interlocked.Increment(ref _activeSequence);
            previousCts = _activeCts;
            previousTask = _activeTask;
            _activeCts = currentCts;
            _activeTask = sessionDone.Task;
            IsScanning = true;
        }

        try
        {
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
                    // Previous session cancellation/failure is expected on restart.
                }
            }

            // If another scan superseded this one while waiting for previous shutdown, exit cleanly without launching a worker.
            if (Volatile.Read(ref _activeSequence) != sequence || currentCts.IsCancellationRequested)
            {
                return new ScanRunOutcome(sequence, ScanCompletionState.Cancelled, Snapshot: null, ErrorMessage: null, DisplayedSnapshot);
            }

            var guardedProgress = progress is null
                ? null
                : new GuardedProgress(progress, () => Volatile.Read(ref _activeSequence) == sequence && !currentCts.IsCancellationRequested);

            var workerTask = _runner(scope, activeLimits, guardedProgress, currentCts.Token);

            try
            {
                var snapshot = await workerTask.ConfigureAwait(false);

                lock (_gate)
                {
                    if (Volatile.Read(ref _activeSequence) != sequence)
                    {
                        return new ScanRunOutcome(sequence, ScanCompletionState.Cancelled, Snapshot: null, ErrorMessage: null, DisplayedSnapshot);
                    }

                    DisplayedSnapshot = snapshot;
                    if (snapshot.CompletionState == ScanCompletionState.Completed)
                    {
                        PreviousCompletedSnapshot = snapshot;
                    }

                    LastCompletionState = snapshot.CompletionState;
                    IsScanning = false;
                    return new ScanRunOutcome(sequence, snapshot.CompletionState, snapshot, ErrorMessage: null, DisplayedSnapshot);
                }
            }
            catch (OperationCanceledException)
            {
                lock (_gate)
                {
                    if (Volatile.Read(ref _activeSequence) == sequence)
                    {
                        // Restore last Completed snapshot if one exists; otherwise preserve an existing Partial snapshot (or null).
                        DisplayedSnapshot = PreviousCompletedSnapshot ?? DisplayedSnapshot;
                        LastCompletionState = ScanCompletionState.Cancelled;
                        IsScanning = false;
                    }

                    return new ScanRunOutcome(sequence, ScanCompletionState.Cancelled, Snapshot: null, ErrorMessage: null, DisplayedSnapshot);
                }
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    if (Volatile.Read(ref _activeSequence) == sequence)
                    {
                        // Preserve prior DisplayedSnapshot on unexpected failure.
                        LastCompletionState = ScanCompletionState.Partial;
                        IsScanning = false;
                    }

                    return new ScanRunOutcome(sequence, ScanCompletionState.Partial, Snapshot: null, ErrorMessage: ex.Message, DisplayedSnapshot);
                }
            }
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
            sessionDone.TrySetResult();
        }
    }

    /// <summary>
    /// Requests cancellation of the active scan and awaits complete worker shutdown.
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
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            cts = _activeCts;
        }

        if (cts is not null)
        {
            try
            {
                // Signal cancellation only; the owning StartScanAsync finally block disposes currentCts
                // after the worker finishes so an active worker never races with CTS disposal.
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private sealed class GuardedProgress(IProgress<ScanProgress> inner, Func<bool> isActive) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value)
        {
            if (isActive())
            {
                inner.Report(value);
            }
        }
    }
}
