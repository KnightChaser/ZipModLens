using System.Buffers;
using System.Text;
using System.Xml;
using ZipModLens.Core.Domain;

namespace ZipModLens.Core.IO;

/// <summary>
/// Bounded, cancellation-aware stream and restricted XML reading helpers.
/// </summary>
public static class BoundedStreamReader
{
    private const int ChunkSize = 8192;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Reads a stream into memory while enforcing a hard upper bound on actual bytes read
    /// (protecting against compressed entries whose declared size is smaller than actual output).
    /// </summary>
    public static byte[] ReadToArrayBounded(
        Stream stream,
        int maxBytes,
        DiagnosticStage stage,
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        using var bufferStream = new MemoryStream(Math.Min(maxBytes, ChunkSize));
        var rented = ArrayPool<byte>.Shared.Rent(ChunkSize);
        long totalRead = 0;

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var remainingAllowed = maxBytes - totalRead;
                var toRead = (int)Math.Min(rented.Length, remainingAllowed + 1);
                var bytesRead = stream.Read(rented, 0, toRead);
                if (bytesRead == 0)
                {
                    break;
                }

                totalRead += bytesRead;
                if (totalRead > maxBytes)
                {
                    throw new BoundedInputException(
                        DiagnosticCode.SizeLimitExceeded,
                        stage,
                        sourcePath,
                        $"Decompressed or streamed payload exceeded the {maxBytes}-byte limit.");
                }

                bufferStream.Write(rented, 0, bytesRead);
            }

            return bufferStream.ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Reads exactly <paramref name="byteCount"/> bytes after validating both <paramref name="maxBytes"/>
    /// and remaining seekable stream length before allocating.
    /// </summary>
    public static byte[] ReadExactBounded(
        Stream stream,
        int byteCount,
        int maxBytes,
        DiagnosticStage stage,
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        var startOffset = stream.CanSeek ? stream.Position : (long?)null;

        if (byteCount < 0)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                stage,
                sourcePath,
                $"Declared length {byteCount} cannot be negative.",
                startOffset);
        }

        if (byteCount > maxBytes)
        {
            throw new BoundedInputException(
                DiagnosticCode.SizeLimitExceeded,
                stage,
                sourcePath,
                $"Declared length {byteCount} exceeds the {maxBytes}-byte limit.",
                startOffset);
        }

        if (stream.CanSeek)
        {
            var remaining = stream.Length - stream.Position;
            if (byteCount > remaining)
            {
                throw new BoundedInputException(
                    DiagnosticCode.ParseError,
                    stage,
                    sourcePath,
                    $"Declared length {byteCount} exceeds remaining stream length ({remaining} bytes).",
                    startOffset);
            }
        }

        if (byteCount == 0)
        {
            return [];
        }

        var result = new byte[byteCount];
        var offset = 0;

        while (offset < byteCount)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = stream.Read(result, offset, byteCount - offset);
            if (read == 0)
            {
                throw new BoundedInputException(
                    DiagnosticCode.ParseError,
                    stage,
                    sourcePath,
                    $"Unexpected end of stream after reading {offset} of {byteCount} expected bytes.",
                    startOffset);
            }

            offset += read;
        }

        return result;
    }

    /// <summary>
    /// Reads a .NET <see cref="BinaryReader"/>-compatible 7-bit length-prefixed UTF-8 string
    /// with strict length and UTF-8 validation.
    /// </summary>
    public static string Read7BitEncodedString(
        Stream stream,
        int maxBytes,
        DiagnosticStage stage,
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);

        var startOffset = stream.CanSeek ? stream.Position : (long?)null;
        var byteLength = Read7BitEncodedInt32(stream, stage, sourcePath, startOffset, cancellationToken);

        if (byteLength < 0)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                stage,
                sourcePath,
                $"Invalid negative 7-bit string length ({byteLength}).",
                startOffset);
        }

        if (byteLength > maxBytes)
        {
            throw new BoundedInputException(
                DiagnosticCode.SizeLimitExceeded,
                stage,
                sourcePath,
                $"7-bit length-prefixed string ({byteLength} bytes) exceeds the {maxBytes}-byte limit.",
                startOffset);
        }

        if (byteLength == 0)
        {
            return string.Empty;
        }

        var bytes = ReadExactBounded(stream, byteLength, maxBytes, stage, sourcePath, cancellationToken);
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                stage,
                sourcePath,
                "Envelope string contains invalid UTF-8 bytes.",
                startOffset,
                ex);
        }
    }

    /// <summary>
    /// Creates an <see cref="XmlReader"/> that prohibits DTDs, disables external XML resolution,
    /// and bounds total document character count.
    /// </summary>
    public static XmlReader CreateRestrictedXmlReader(Stream stream, InputLimits limits)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = limits.MaxXmlCharacters,
            MaxCharactersFromEntities = 0,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            CloseInput = false
        };

        return XmlReader.Create(stream, settings);
    }

    private static int Read7BitEncodedInt32(
        Stream stream,
        DiagnosticStage stage,
        string sourcePath,
        long? startOffset,
        CancellationToken cancellationToken)
    {
        uint result = 0;
        var shift = 0;

        for (var i = 0; i < 5; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var nextByte = stream.ReadByte();
            if (nextByte < 0)
            {
                throw new BoundedInputException(
                    DiagnosticCode.ParseError,
                    stage,
                    sourcePath,
                    "Unexpected end of stream while reading 7-bit encoded length.",
                    startOffset);
            }

            if (i == 4 && (nextByte & 0xF8) != 0)
            {
                throw new BoundedInputException(
                    DiagnosticCode.ParseError,
                    stage,
                    sourcePath,
                    "7-bit encoded length overflows 32-bit signed integer.",
                    startOffset);
            }

            result |= (uint)(nextByte & 0x7F) << shift;
            if ((nextByte & 0x80) == 0)
            {
                return unchecked((int)result);
            }

            shift += 7;
        }

        throw new BoundedInputException(
            DiagnosticCode.ParseError,
            stage,
            sourcePath,
            "Malformed 7-bit encoded length exceeded 5 bytes.",
            startOffset);
    }
}
