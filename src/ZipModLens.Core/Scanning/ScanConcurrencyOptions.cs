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
        var total = Math.Clamp(Environment.ProcessorCount, 2, 12);
        var mod = Math.Clamp(Environment.ProcessorCount, 2, 8);
        var card = Math.Clamp(Math.Max(1, Environment.ProcessorCount / 2), 1, 8);
        return new ScanConcurrencyOptions(total, mod, card, ScanSchedulingMode.Concurrent);
    }

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxTotalConcurrency, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxModConcurrency, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxCardConcurrency, 1);
    }
}
