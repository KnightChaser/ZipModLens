using System.Buffers.Binary;
using ZipModLens.Core.Domain;
using ZipModLens.Core.IO;

namespace ZipModLens.Core.Readers;

/// <summary>
/// Result of walking a PNG stream structurally to locate the byte immediately following <c>IEND</c>.
/// </summary>
public sealed record PngBoundaryResult(
    long? PostIendOffset,
    bool HasTrailingPayload,
    Diagnostic? Diagnostic)
{
    public bool IsValidPng => PostIendOffset.HasValue && Diagnostic is null;
}

/// <summary>
/// Structurally validates PNG chunks per W3C PNG (Third Edition) and locates the exact byte offset
/// after the mandatory zero-length <c>IEND</c> chunk without ever scanning raw bytes.
/// </summary>
public static class PngReader
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] IendType = [0x49, 0x45, 0x4E, 0x44]; // "IEND"
    private static readonly byte[] IendCrc = [0xAE, 0x42, 0x60, 0x82];

    /// <summary>
    /// Walks PNG chunks from offset 0 of <paramref name="stream"/> and returns the first byte after <c>IEND</c>.
    /// </summary>
    public static PngBoundaryResult FindPostIendOffset(
        Stream stream,
        string sourcePath,
        InputLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(sourcePath);

        if (!stream.CanSeek)
        {
            throw new ArgumentException("PNG stream must be seekable.", nameof(stream));
        }

        var activeLimits = limits ?? InputLimits.Default;
        activeLimits.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        if (stream.Length > activeLimits.MaxCardFileBytes)
        {
            return Failed(
                DiagnosticCode.SizeLimitExceeded,
                sourcePath,
                $"PNG file length ({stream.Length} bytes) exceeds the {activeLimits.MaxCardFileBytes}-byte limit.",
                offset: 0);
        }

        stream.Position = 0;

        Span<byte> sigBuffer = stackalloc byte[8];
        if (!TryReadExact(stream, sigBuffer) || !sigBuffer.SequenceEqual(PngSignature))
        {
            return Failed(
                DiagnosticCode.ParseError,
                sourcePath,
                "File does not begin with a valid 8-byte PNG signature.",
                offset: 0);
        }

        Span<byte> chunkHeader = stackalloc byte[8];
        Span<byte> crcBuffer = stackalloc byte[4];

        while (stream.Position < stream.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunkStart = stream.Position;

            if (stream.Length - chunkStart < 12)
            {
                return Failed(
                    DiagnosticCode.ParseError,
                    sourcePath,
                    "Truncated PNG chunk header before IEND.",
                    offset: chunkStart);
            }

            if (!TryReadExact(stream, chunkHeader))
            {
                return Failed(
                    DiagnosticCode.ParseError,
                    sourcePath,
                    "Unexpected end of stream reading PNG chunk header.",
                    offset: chunkStart);
            }

            var chunkLength = BinaryPrimitives.ReadUInt32BigEndian(chunkHeader[..4]);
            if (chunkLength > int.MaxValue)
            {
                return Failed(
                    DiagnosticCode.ParseError,
                    sourcePath,
                    $"PNG chunk length ({chunkLength}) exceeds the W3C PNG maximum (2^31 - 1).",
                    offset: chunkStart);
            }

            var chunkType = chunkHeader[4..8];
            if (!IsValidAsciiChunkType(chunkType))
            {
                return Failed(
                    DiagnosticCode.ParseError,
                    sourcePath,
                    "PNG chunk type contains non-ASCII-letter bytes.",
                    offset: chunkStart + 4);
            }

            if (!CheckedOffset.TryValidateAbsoluteRange(
                    stream.Position,
                    chunkLength,
                    4,
                    stream.Length,
                    out var crcOffset,
                    out var nextChunkOffset))
            {
                return Failed(
                    DiagnosticCode.ParseError,
                    sourcePath,
                    $"PNG chunk payload ({chunkLength} bytes) and CRC extend past end of file.",
                    offset: chunkStart);
            }

            if (chunkType.SequenceEqual(IendType))
            {
                if (chunkLength != 0)
                {
                    return Failed(
                        DiagnosticCode.ParseError,
                        sourcePath,
                        $"PNG IEND chunk must have length 0, found {chunkLength}.",
                        offset: chunkStart);
                }

                if (!TryReadExact(stream, crcBuffer) || !crcBuffer.SequenceEqual(IendCrc))
                {
                    return Failed(
                        DiagnosticCode.ParseError,
                        sourcePath,
                        "PNG IEND chunk CRC does not match the mandatory value AE 42 60 82.",
                        offset: crcOffset);
                }

                return new PngBoundaryResult(
                    PostIendOffset: nextChunkOffset,
                    HasTrailingPayload: nextChunkOffset < stream.Length,
                    Diagnostic: null);
            }

            stream.Position = nextChunkOffset;
        }

        return Failed(
            DiagnosticCode.ParseError,
            sourcePath,
            "PNG stream ended without an IEND chunk.",
            offset: stream.Length);
    }

    private static bool IsValidAsciiChunkType(ReadOnlySpan<byte> type)
    {
        for (var i = 0; i < 4; i++)
        {
            var b = type[i];
            var isUpper = b is >= (byte)'A' and <= (byte)'Z';
            var isLower = b is >= (byte)'a' and <= (byte)'z';
            if (!isUpper && !isLower)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryReadExact(Stream stream, Span<byte> destination)
    {
        var total = 0;
        while (total < destination.Length)
        {
            var read = stream.Read(destination[total..]);
            if (read == 0)
            {
                return false;
            }

            total += read;
        }

        return true;
    }

    private static PngBoundaryResult Failed(DiagnosticCode code, string sourcePath, string message, long offset) =>
        new(
            PostIendOffset: null,
            HasTrailingPayload: false,
            Diagnostic: new Diagnostic(code, DiagnosticSeverity.Error, sourcePath, DiagnosticStage.Png, message, offset));
}
