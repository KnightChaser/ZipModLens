namespace ZipModLens.Core.Scanning;

/// <summary>
/// Serializes and throttles scan progress publication across concurrent mod and card workers,
/// guaranteeing monotonic processed counts within each stage, consistent combined totals,
/// delivery of final stage progress (including empty directories), and suppression of late events after stop.
/// </summary>
internal sealed class ScanProgressPublisher
{
    private readonly Guid _scanId;
    private readonly IProgress<ScanProgress>? _sink;
    private readonly int _throttleMs;
    private readonly object _publishGate = new();

    private int _modsDone;
    private int _modsTotal;
    private int _modsTotalKnown;
    private int _cardsDone;
    private int _cardsTotal;
    private int _cardsTotalKnown;

    private long _lastPublishTickMs;
    private int _lastScanningDone;
    private int _lastScanningTotal;
    private bool _stopped;

    public ScanProgressPublisher(Guid scanId, IProgress<ScanProgress>? sink, int throttleMs = 50)
    {
        _scanId = scanId;
        _sink = sink;
        _throttleMs = Math.Max(0, throttleMs);
    }

    public void ReportPhase(string phase, int processed, int total)
    {
        if (_sink is null)
        {
            return;
        }

        lock (_publishGate)
        {
            if (_stopped)
            {
                return;
            }

            _sink.Report(new ScanProgress(_scanId, phase, processed, total));
        }
    }

    public void SetModTotal(int total)
    {
        Volatile.Write(ref _modsTotal, Math.Max(0, total));
        Volatile.Write(ref _modsTotalKnown, 1);
        PublishScanningSnapshot(force: true);
    }

    public void SetCardTotal(int total)
    {
        Volatile.Write(ref _cardsTotal, Math.Max(0, total));
        Volatile.Write(ref _cardsTotalKnown, 1);
        PublishScanningSnapshot(force: true);
    }

    public void IncrementModProcessed()
    {
        var done = Interlocked.Increment(ref _modsDone);
        var total = Volatile.Read(ref _modsTotal);
        if (done == total)
        {
            PublishScanningSnapshot(force: true);
        }
        else
        {
            TryPublishThrottled();
        }
    }

    public void IncrementCardProcessed()
    {
        var done = Interlocked.Increment(ref _cardsDone);
        var total = Volatile.Read(ref _cardsTotal);
        if (done == total)
        {
            PublishScanningSnapshot(force: true);
        }
        else
        {
            TryPublishThrottled();
        }
    }

    public void FlushScanningFinal() => PublishScanningSnapshot(force: true);

    public void Stop()
    {
        lock (_publishGate)
        {
            _stopped = true;
        }
    }

    private void TryPublishThrottled()
    {
        if (_sink is null)
        {
            return;
        }

        var now = Environment.TickCount64;
        var prev = Volatile.Read(ref _lastPublishTickMs);
        if (now - prev < _throttleMs)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _lastPublishTickMs, now, prev) != prev)
        {
            return;
        }

        PublishScanningSnapshot(force: false);
    }

    private void PublishScanningSnapshot(bool force)
    {
        if (_sink is null)
        {
            return;
        }

        lock (_publishGate)
        {
            if (_stopped)
            {
                return;
            }

            var mKnown = Volatile.Read(ref _modsTotalKnown) != 0;
            var cKnown = Volatile.Read(ref _cardsTotalKnown) != 0;
            var mTot = Volatile.Read(ref _modsTotal);
            var cTot = Volatile.Read(ref _cardsTotal);
            var mDone = Math.Min(Volatile.Read(ref _modsDone), mTot);
            var cDone = Math.Min(Volatile.Read(ref _cardsDone), cTot);

            var combinedDone = mDone + cDone;
            var combinedTotal = mTot + cTot;

            // Enforce monotonic processed count within the scanning stage.
            if (combinedDone < _lastScanningDone)
            {
                combinedDone = _lastScanningDone;
            }

            // Once both totals are known, combinedTotal must not regress either.
            if (mKnown && cKnown && combinedTotal < _lastScanningTotal)
            {
                combinedTotal = _lastScanningTotal;
            }

            if (!force && combinedDone == _lastScanningDone && combinedTotal == _lastScanningTotal)
            {
                return;
            }

            _lastScanningDone = combinedDone;
            if (mKnown && cKnown)
            {
                _lastScanningTotal = combinedTotal;
            }

            Volatile.Write(ref _lastPublishTickMs, Environment.TickCount64);

            var phase = (mKnown, cKnown) switch
            {
                (true, true) => $"Scanning mods ({mDone}/{mTot}) & cards ({cDone}/{cTot})",
                (true, false) => $"Scanning mods ({mDone}/{mTot}) & discovering cards...",
                (false, true) => $"Discovering mods... & scanning cards ({cDone}/{cTot})",
                _ => "Discovering mods & cards"
            };

            // Report 0 total while discovery is still in progress so percentage cannot jump backwards.
            var reportedTotal = (mKnown && cKnown) ? combinedTotal : 0;
            _sink.Report(new ScanProgress(_scanId, phase, combinedDone, reportedTotal));
        }
    }
}
