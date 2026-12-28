namespace ZipModLens.Core.IO;

/// <summary>
/// Concrete safety limits enforced during archive, XML, PNG, card envelope, and MessagePack parsing.
/// </summary>
public sealed record InputLimits
{
    /// <summary>
    /// Default conservative limits sized for HS2 DX archives and character cards.
    /// </summary>
    public static InputLimits Default { get; } = new();

    /// <summary>Maximum decompressed bytes read from <c>manifest.xml</c> (default: 4 MiB).</summary>
    public int MaxManifestBytes { get; init; } = 4 * 1024 * 1024;

    /// <summary>Maximum decompressed bytes read from a single character CSV entry (default: 16 MiB).</summary>
    public int MaxCsvEntryBytes { get; init; } = 16 * 1024 * 1024;

    /// <summary>Maximum XML characters permitted in <c>manifest.xml</c> (default: 4,194,304).</summary>
    public long MaxXmlCharacters { get; init; } = 4 * 1024 * 1024;

    /// <summary>Maximum total file size accepted for a character card PNG (default: 128 MiB).</summary>
    public long MaxCardFileBytes { get; init; } = 128L * 1024 * 1024;

    /// <summary>Maximum byte length of a 7-bit length-prefixed card envelope string (default: 4 KiB).</summary>
    public int MaxEnvelopeStringBytes { get; init; } = 4 * 1024;

    /// <summary>Maximum byte length of the MessagePack <c>BlockHeader</c> directory (default: 1 MiB).</summary>
    public int MaxBlockHeaderBytes { get; init; } = 1 * 1024 * 1024;

    /// <summary>Maximum byte length of the <c>KKEx</c> extended-save block (default: 64 MiB).</summary>
    public int MaxKkexBlockBytes { get; init; } = 64 * 1024 * 1024;

    /// <summary>Maximum nesting depth for MessagePack structures, including skipped values (default: 32).</summary>
    public int MaxMessagePackDepth { get; init; } = 32;

    /// <summary>Maximum element count for a single MessagePack array or map (default: 100,000).</summary>
    public int MaxMessagePackCollectionCount { get; init; } = 100_000;

    /// <summary>Maximum byte length for a single MessagePack string (default: 1 MiB).</summary>
    public int MaxMessagePackStringBytes { get; init; } = 1 * 1024 * 1024;

    /// <summary>Maximum byte length for a single MessagePack binary payload (default: 16 MiB).</summary>
    public int MaxMessagePackBinaryBytes { get; init; } = 16 * 1024 * 1024;

    /// <summary>Maximum number of ZIP entries inspected per archive (default: 50,000).</summary>
    public int MaxZipEntries { get; init; } = 50_000;

    /// <summary>
    /// Validates that all configured limits are strictly positive.
    /// </summary>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxManifestBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxCsvEntryBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxXmlCharacters);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxCardFileBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxEnvelopeStringBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxBlockHeaderBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxKkexBlockBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxMessagePackDepth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxMessagePackCollectionCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxMessagePackStringBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxMessagePackBinaryBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxZipEntries);
    }
}
