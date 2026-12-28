namespace ZipModLens.Core.Scanning;

/// <summary>
/// Controls whether mod archive scanning and character card scanning run concurrently or sequentially.
/// </summary>
public enum ScanSchedulingMode
{
    Concurrent = 0,
    Sequential = 1
}

/// <summary>
/// Bounded concurrency configuration for end-to-end scanning.
/// Enforces explicit upper limits on global, mod, and card file-analysis parallelism.
/// </summary>
public sealed record ScanConcurrencyOptions(
    int MaxTotalConcurrency,
    int MaxModConcurrency,
    int MaxCardConcurrency,
    ScanSchedulingMode SchedulingMode = ScanSchedulingMode.Concurrent)
{
    /// <summary>
    /// Default bounded concurrency configuration sized from processor count without exceeding global bounds.
    /// </summary>
    public static ScanConcurrencyOptions Default { get; } = CreateDefault();

    public static ScanConcurrencyOptions CreateDefault()
    {
        // Selected from TASK-11 benchmarks on 6,729 zipmods + 1,338 cards:
        // Config D (4 mod / 4 card / 8 total, Concurrent) achieved ~3.1x speedup over sequential 1/1
        // with lowest CPU time, low variance, and bounded memory without the 32-worker working-set spike.
        var total = Math.Clamp(Environment.ProcessorCount, 2, 8);
        var mod = Math.Clamp(Environment.ProcessorCount, 1, 4);
        var card = Math.Clamp(Environment.ProcessorCount, 1, 4);
        return new ScanConcurrencyOptions(total, mod, card, ScanSchedulingMode.Concurrent);
    }

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxTotalConcurrency, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxModConcurrency, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxCardConcurrency, 1);
    }
}
