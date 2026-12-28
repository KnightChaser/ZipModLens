namespace ZipModLens.Core.IO;

/// <summary>
/// Checked 64-bit offset and range validation helpers preventing integer overflow and out-of-bounds seeks.
/// </summary>
public static class CheckedOffset
{
    /// <summary>
    /// Adds two 64-bit signed integers with overflow detection.
    /// </summary>
    public static bool TryAdd(long left, long right, out long result)
    {
        try
        {
            result = checked(left + right);
            return true;
        }
        catch (OverflowException)
        {
            result = 0;
            return false;
        }
    }

    /// <summary>
    /// Validates a relative sub-interval <c>[relativeOffset, relativeOffset + length)</c> within a region of size <paramref name="regionLength"/>.
    /// </summary>
    public static bool TryValidateSubRange(
        long relativeOffset,
        long length,
        long regionLength,
        out long relativeEnd)
    {
        relativeEnd = 0;
        if (relativeOffset < 0 || length < 0 || regionLength < 0)
        {
            return false;
        }

        if (!TryAdd(relativeOffset, length, out var end))
        {
            return false;
        }

        if (end > regionLength)
        {
            return false;
        }

        relativeEnd = end;
        return true;
    }

    /// <summary>
    /// Validates an absolute stream range <c>[baseOffset + relativeOffset, baseOffset + relativeOffset + length)</c>
    /// against <paramref name="streamLength"/> using checked arithmetic.
    /// </summary>
    public static bool TryValidateAbsoluteRange(
        long baseOffset,
        long relativeOffset,
        long length,
        long streamLength,
        out long absoluteStart,
        out long absoluteEnd)
    {
        absoluteStart = 0;
        absoluteEnd = 0;

        if (baseOffset < 0 || relativeOffset < 0 || length < 0 || streamLength < 0)
        {
            return false;
        }

        if (!TryAdd(baseOffset, relativeOffset, out var start))
        {
            return false;
        }

        if (!TryAdd(start, length, out var end))
        {
            return false;
        }

        if (end > streamLength)
        {
            return false;
        }

        absoluteStart = start;
        absoluteEnd = end;
        return true;
    }
}
