using System.Buffers.Binary;
using System.Collections.Immutable;
using MessagePack;
using ZipModLens.Core.Domain;
using ZipModLens.Core.IO;

namespace ZipModLens.Core.Readers;

/// <summary>
/// Validated descriptor entry from an HS2/AI character card <c>BlockHeader</c>.
/// </summary>
public sealed record BlockDescriptor(string Name, string Version, long Pos, long Size);

/// <summary>
/// Parsed variable-length HS2/AI character card envelope, validated block directory,
/// and optional raw <c>KKEx</c> v3 payload slice.
/// </summary>
public sealed record HS2CardEnvelope(
    int LoadProductNo,
    string Marker,
    string LoadVersion,
    int Language,
    string UserId,
    string DataId,
    long DataBaseOffset,
    long DataLength,
    CardOriginEvidence OriginEvidence,
    ImmutableArray<BlockDescriptor> Blocks,
    BlockDescriptor? KkexBlock,
    byte[]? KkexBytes);

/// <summary>
/// Result of reading an HS2/AI character card binary envelope and directory.
/// </summary>
public sealed record HS2CardReadResult(
    HS2CardEnvelope? Envelope,
    ImmutableArray<Diagnostic> Diagnostics)
{
    public bool IsSuccess => Envelope is not null;
}

/// <summary>
/// Reads the variable-length binary envelope and MessagePack <c>BlockHeader</c> directory
/// immediately following the PNG <c>IEND</c> boundary.
/// </summary>
public static class HS2CardReader
{
    public const string SupportedMarker = "【AIS_Chara】";
    public const string KkexBlockName = "KKEx";
    public const string SupportedKkexVersion = "3";

    /// <summary>
    /// Reads and validates an HS2/AI character card stream from offset 0 without closing it.
    /// </summary>
    public static HS2CardReadResult ReadStream(
        Stream stream,
        string sourcePath,
        InputLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(sourcePath);

        var activeLimits = limits ?? InputLimits.Default;
        activeLimits.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        var png = PngReader.FindPostIendOffset(stream, sourcePath, activeLimits, cancellationToken);
        if (!png.IsValidPng)
        {
            return Failed(png.Diagnostic!);
        }

        if (!png.HasTrailingPayload)
        {
            return Failed(new Diagnostic(
                DiagnosticCode.ImageOnlyPng,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.CardEnvelope,
                "PNG ends at IEND and contains no character card envelope.",
                png.PostIendOffset));
        }

        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        stream.Position = png.PostIendOffset!.Value;

        try
        {
            var loadProductNo = ReadInt32LittleEndian(stream, DiagnosticStage.CardEnvelope, sourcePath, cancellationToken);
            if (loadProductNo < 0)
            {
                return Failed(new Diagnostic(
                    DiagnosticCode.ParseError,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.CardEnvelope,
                    $"Invalid negative loadProductNo ({loadProductNo}).",
                    png.PostIendOffset));
            }

            var markerOffset = stream.Position;
            var marker = BoundedStreamReader.Read7BitEncodedString(
                stream,
                activeLimits.MaxEnvelopeStringBytes,
                DiagnosticStage.CardEnvelope,
                sourcePath,
                cancellationToken);

            if (!string.Equals(marker, SupportedMarker, StringComparison.Ordinal))
            {
                return Failed(new Diagnostic(
                    DiagnosticCode.UnsupportedFormat,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.CardEnvelope,
                    $"Unsupported card marker '{marker}' (supported: '{SupportedMarker}').",
                    markerOffset));
            }

            var versionOffset = stream.Position;
            var loadVersion = BoundedStreamReader.Read7BitEncodedString(
                stream,
                activeLimits.MaxEnvelopeStringBytes,
                DiagnosticStage.CardEnvelope,
                sourcePath,
                cancellationToken);

            if (!Version.TryParse(loadVersion, out var parsedVersion))
            {
                return Failed(new Diagnostic(
                    DiagnosticCode.ParseError,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.CardEnvelope,
                    $"Invalid card loadVersion '{loadVersion}'.",
                    versionOffset));
            }

            if (parsedVersion.Major is < 0 or > 1)
            {
                return Failed(new Diagnostic(
                    DiagnosticCode.UnsupportedFormat,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.CardEnvelope,
                    $"Unsupported card loadVersion '{loadVersion}'.",
                    versionOffset));
            }

            var language = ReadInt32LittleEndian(stream, DiagnosticStage.CardEnvelope, sourcePath, cancellationToken);

            var userId = BoundedStreamReader.Read7BitEncodedString(
                stream,
                activeLimits.MaxEnvelopeStringBytes,
                DiagnosticStage.CardEnvelope,
                sourcePath,
                cancellationToken);

            var dataId = BoundedStreamReader.Read7BitEncodedString(
                stream,
                activeLimits.MaxEnvelopeStringBytes,
                DiagnosticStage.CardEnvelope,
                sourcePath,
                cancellationToken);

            var headerLenOffset = stream.Position;
            var headerLength = ReadInt32LittleEndian(stream, DiagnosticStage.BlockDirectory, sourcePath, cancellationToken);
            if (headerLength <= 0)
            {
                return Failed(new Diagnostic(
                    DiagnosticCode.ParseError,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.BlockDirectory,
                    $"BlockHeader length must be positive, found {headerLength}.",
                    headerLenOffset));
            }

            var blockHeaderBytes = BoundedStreamReader.ReadExactBounded(
                stream,
                headerLength,
                activeLimits.MaxBlockHeaderBytes,
                DiagnosticStage.BlockDirectory,
                sourcePath,
                cancellationToken);

            var blocks = ParseBlockHeader(blockHeaderBytes, activeLimits, sourcePath, cancellationToken);

            var dataLenOffset = stream.Position;
            var dataLength = ReadInt64LittleEndian(stream, DiagnosticStage.BlockDirectory, sourcePath, cancellationToken);
            if (dataLength < 0)
            {
                return Failed(new Diagnostic(
                    DiagnosticCode.ParseError,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.BlockDirectory,
                    $"Data region length cannot be negative ({dataLength}).",
                    dataLenOffset));
            }

            var dataBase = stream.Position;
            if (!CheckedOffset.TryValidateAbsoluteRange(dataBase, 0, dataLength, stream.Length, out _, out var dataEnd))
            {
                return Failed(new Diagnostic(
                    DiagnosticCode.ParseError,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.BlockDirectory,
                    $"Declared data region ({dataLength} bytes at offset {dataBase}) exceeds file length ({stream.Length} bytes).",
                    dataBase));
            }

            if (dataEnd < stream.Length)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCode.TrailingDataAfterPayload,
                    DiagnosticSeverity.Warning,
                    sourcePath,
                    DiagnosticStage.BlockDirectory,
                    $"Found {stream.Length - dataEnd} trailing byte(s) after declared data region.",
                    dataEnd));
            }

            // Validate every block interval against declared dataLength and reject overlapping nonempty intervals.
            var nonemptyBlocks = new List<BlockDescriptor>(blocks.Length);
            BlockDescriptor? kkexBlock = null;
            var kkexCount = 0;
            var hasHs2SpecificBlocks = false;

            foreach (var block in blocks)
            {
                if (!CheckedOffset.TryValidateSubRange(block.Pos, block.Size, dataLength, out _))
                {
                    return Failed(new Diagnostic(
                        DiagnosticCode.InvalidBlockInterval,
                        DiagnosticSeverity.Error,
                        sourcePath,
                        DiagnosticStage.BlockDirectory,
                        $"Block '{block.Name}' interval [{block.Pos}, +{block.Size}) is invalid or exceeds dataLength ({dataLength}).",
                        dataBase));
                }

                if (block.Size > 0)
                {
                    nonemptyBlocks.Add(block);
                }

                if (string.Equals(block.Name, "Parameter2", StringComparison.Ordinal)
                    || string.Equals(block.Name, "GameInfo2", StringComparison.Ordinal))
                {
                    hasHs2SpecificBlocks = true;
                }

                if (string.Equals(block.Name, KkexBlockName, StringComparison.Ordinal))
                {
                    kkexCount++;
                    kkexBlock = block;
                }
            }

            if (kkexCount > 1)
            {
                return Failed(new Diagnostic(
                    DiagnosticCode.DuplicateKkexDescriptor,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.BlockDirectory,
                    $"BlockHeader contains {kkexCount} duplicate '{KkexBlockName}' descriptors.",
                    headerLenOffset));
            }

            nonemptyBlocks.Sort(static (a, b) => a.Pos.CompareTo(b.Pos));
            for (var i = 1; i < nonemptyBlocks.Count; i++)
            {
                var prev = nonemptyBlocks[i - 1];
                var curr = nonemptyBlocks[i];
                if (!CheckedOffset.TryAdd(prev.Pos, prev.Size, out var prevEnd) || prevEnd > curr.Pos)
                {
                    return Failed(new Diagnostic(
                        DiagnosticCode.OverlappingBlocks,
                        DiagnosticSeverity.Error,
                        sourcePath,
                        DiagnosticStage.BlockDirectory,
                        $"Block '{prev.Name}' ([{prev.Pos}, +{prev.Size})) overlaps with '{curr.Name}' ([{curr.Pos}, +{curr.Size})).",
                        dataBase));
                }
            }

            byte[]? kkexBytes = null;
            if (kkexBlock is not null)
            {
                if (!string.Equals(kkexBlock.Version, SupportedKkexVersion, StringComparison.Ordinal))
                {
                    return Failed(new Diagnostic(
                        DiagnosticCode.UnsupportedKkexVersion,
                        DiagnosticSeverity.Error,
                        sourcePath,
                        DiagnosticStage.ExtendedSave,
                        $"Unsupported KKEx block version '{kkexBlock.Version}' (supported: '{SupportedKkexVersion}').",
                        dataBase + kkexBlock.Pos));
                }

                if (kkexBlock.Size == 0)
                {
                    return Failed(new Diagnostic(
                        DiagnosticCode.ParseError,
                        DiagnosticSeverity.Error,
                        sourcePath,
                        DiagnosticStage.ExtendedSave,
                        "KKEx block has zero byte length.",
                        dataBase + kkexBlock.Pos));
                }

                if (kkexBlock.Size > activeLimits.MaxKkexBlockBytes)
                {
                    return Failed(new Diagnostic(
                        DiagnosticCode.SizeLimitExceeded,
                        DiagnosticSeverity.Error,
                        sourcePath,
                        DiagnosticStage.ExtendedSave,
                        $"KKEx block length ({kkexBlock.Size} bytes) exceeds the {activeLimits.MaxKkexBlockBytes}-byte limit.",
                        dataBase + kkexBlock.Pos));
                }

                stream.Position = dataBase + kkexBlock.Pos;
                kkexBytes = BoundedStreamReader.ReadExactBounded(
                    stream,
                    (int)kkexBlock.Size,
                    activeLimits.MaxKkexBlockBytes,
                    DiagnosticStage.ExtendedSave,
                    sourcePath,
                    cancellationToken);
            }

            var origin = hasHs2SpecificBlocks
                ? CardOriginEvidence.HoneySelect2BlocksPresent
                : CardOriginEvidence.AiShoujoOnly;

            var envelope = new HS2CardEnvelope(
                LoadProductNo: loadProductNo,
                Marker: marker,
                LoadVersion: loadVersion,
                Language: language,
                UserId: userId,
                DataId: dataId,
                DataBaseOffset: dataBase,
                DataLength: dataLength,
                OriginEvidence: origin,
                Blocks: blocks,
                KkexBlock: kkexBlock,
                KkexBytes: kkexBytes);

            return new HS2CardReadResult(envelope, diagnostics.ToImmutable());
        }
        catch (BoundedInputException ex)
        {
            return Failed(ex.ToDiagnostic());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OverflowException ex)
        {
            return Failed(new Diagnostic(
                DiagnosticCode.ParseError,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.CardEnvelope,
                $"Numeric overflow while parsing card envelope: {ex.Message}"));
        }
        catch (IOException ex)
        {
            return Failed(new Diagnostic(
                DiagnosticCode.IoError,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.CardEnvelope,
                $"I/O error while reading card envelope: {ex.Message}"));
        }
    }

    private static ImmutableArray<BlockDescriptor> ParseBlockHeader(
        byte[] blockHeaderBytes,
        InputLimits limits,
        string sourcePath,
        CancellationToken cancellationToken)
    {
        var reader = new MessagePackReader(blockHeaderBytes);

        try
        {
            if (reader.NextMessagePackType != MessagePackType.Map)
            {
                throw new BoundedInputException(
                    DiagnosticCode.ParseError,
                    DiagnosticStage.BlockDirectory,
                    sourcePath,
                    "BlockHeader root MessagePack token must be a map.");
            }

            BoundedMessagePackGuard.EnsureDepth(1, limits, DiagnosticStage.BlockDirectory, sourcePath);
            var mapCount = reader.ReadMapHeader();
            BoundedMessagePackGuard.EnsureCollectionCount(mapCount, limits, DiagnosticStage.BlockDirectory, sourcePath);

            var foundLstInfo = false;
            var descriptors = ImmutableArray.CreateBuilder<BlockDescriptor>();

            for (var i = 0; i < mapCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.NextMessagePackType != MessagePackType.String)
                {
                    BoundedMessagePackGuard.SkipBounded(ref reader, limits, 1, DiagnosticStage.BlockDirectory, sourcePath, cancellationToken);
                    BoundedMessagePackGuard.SkipBounded(ref reader, limits, 1, DiagnosticStage.BlockDirectory, sourcePath, cancellationToken);
                    continue;
                }

                var key = ReadBoundedString(ref reader, limits, DiagnosticStage.BlockDirectory, sourcePath);
                if (!string.Equals(key, "lstInfo", StringComparison.Ordinal))
                {
                    BoundedMessagePackGuard.SkipBounded(ref reader, limits, 1, DiagnosticStage.BlockDirectory, sourcePath, cancellationToken);
                    continue;
                }

                if (foundLstInfo)
                {
                    throw new BoundedInputException(
                        DiagnosticCode.ParseError,
                        DiagnosticStage.BlockDirectory,
                        sourcePath,
                        "BlockHeader contains duplicate 'lstInfo' keys.");
                }

                foundLstInfo = true;

                if (reader.NextMessagePackType != MessagePackType.Array)
                {
                    throw new BoundedInputException(
                        DiagnosticCode.ParseError,
                        DiagnosticStage.BlockDirectory,
                        sourcePath,
                        "BlockHeader 'lstInfo' must be a MessagePack array.");
                }

                BoundedMessagePackGuard.EnsureDepth(2, limits, DiagnosticStage.BlockDirectory, sourcePath);
                var arrayCount = reader.ReadArrayHeader();
                BoundedMessagePackGuard.EnsureCollectionCount(arrayCount, limits, DiagnosticStage.BlockDirectory, sourcePath);

                for (var j = 0; j < arrayCount; j++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    descriptors.Add(ReadBlockDescriptor(ref reader, limits, sourcePath, cancellationToken));
                }
            }

            if (!foundLstInfo)
            {
                throw new BoundedInputException(
                    DiagnosticCode.ParseError,
                    DiagnosticStage.BlockDirectory,
                    sourcePath,
                    "BlockHeader is missing required 'lstInfo' array.");
            }

            if (!reader.End)
            {
                throw new BoundedInputException(
                    DiagnosticCode.ParseError,
                    DiagnosticStage.BlockDirectory,
                    sourcePath,
                    "BlockHeader contains unexpected trailing bytes.");
            }

            return descriptors.ToImmutable();
        }
        catch (BoundedInputException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is MessagePackSerializationException or EndOfStreamException or InvalidOperationException or OverflowException or System.Text.DecoderFallbackException)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                DiagnosticStage.BlockDirectory,
                sourcePath,
                $"Malformed BlockHeader MessagePack payload: {ex.Message}",
                innerException: ex);
        }
    }

    private static BlockDescriptor ReadBlockDescriptor(
        ref MessagePackReader reader,
        InputLimits limits,
        string sourcePath,
        CancellationToken cancellationToken)
    {
        if (reader.NextMessagePackType != MessagePackType.Map)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                DiagnosticStage.BlockDirectory,
                sourcePath,
                "BlockHeader descriptor entry must be a MessagePack map.");
        }

        BoundedMessagePackGuard.EnsureDepth(3, limits, DiagnosticStage.BlockDirectory, sourcePath);
        var fieldCount = reader.ReadMapHeader();
        BoundedMessagePackGuard.EnsureCollectionCount(fieldCount, limits, DiagnosticStage.BlockDirectory, sourcePath);

        string? name = null;
        string? version = null;
        long? pos = null;
        long? size = null;

        for (var i = 0; i < fieldCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NextMessagePackType != MessagePackType.String)
            {
                BoundedMessagePackGuard.SkipBounded(ref reader, limits, 3, DiagnosticStage.BlockDirectory, sourcePath, cancellationToken);
                BoundedMessagePackGuard.SkipBounded(ref reader, limits, 3, DiagnosticStage.BlockDirectory, sourcePath, cancellationToken);
                continue;
            }

            var fieldKey = ReadBoundedString(ref reader, limits, DiagnosticStage.BlockDirectory, sourcePath);
            switch (fieldKey)
            {
                case "name":
                    if (name is not null)
                    {
                        throw new BoundedInputException(DiagnosticCode.ParseError, DiagnosticStage.BlockDirectory, sourcePath, "Duplicate 'name' key in BlockHeader descriptor.");
                    }

                    name = ReadBoundedString(ref reader, limits, DiagnosticStage.BlockDirectory, sourcePath);
                    break;

                case "version":
                    if (version is not null)
                    {
                        throw new BoundedInputException(DiagnosticCode.ParseError, DiagnosticStage.BlockDirectory, sourcePath, "Duplicate 'version' key in BlockHeader descriptor.");
                    }

                    version = ReadBoundedString(ref reader, limits, DiagnosticStage.BlockDirectory, sourcePath);
                    break;

                case "pos":
                    if (pos.HasValue)
                    {
                        throw new BoundedInputException(DiagnosticCode.ParseError, DiagnosticStage.BlockDirectory, sourcePath, "Duplicate 'pos' key in BlockHeader descriptor.");
                    }

                    pos = reader.ReadInt64();
                    break;

                case "size":
                    if (size.HasValue)
                    {
                        throw new BoundedInputException(DiagnosticCode.ParseError, DiagnosticStage.BlockDirectory, sourcePath, "Duplicate 'size' key in BlockHeader descriptor.");
                    }

                    size = reader.ReadInt64();
                    break;

                default:
                    BoundedMessagePackGuard.SkipBounded(ref reader, limits, 3, DiagnosticStage.BlockDirectory, sourcePath, cancellationToken);
                    break;
            }
        }

        if (name is null || version is null || !pos.HasValue || !size.HasValue)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                DiagnosticStage.BlockDirectory,
                sourcePath,
                "BlockHeader descriptor is missing one or more required fields (name, version, pos, size).");
        }

        return new BlockDescriptor(name, version, pos.Value, size.Value);
    }

    private static string ReadBoundedString(
        ref MessagePackReader reader,
        InputLimits limits,
        DiagnosticStage stage,
        string sourcePath)
    {
        if (reader.NextMessagePackType != MessagePackType.String)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                stage,
                sourcePath,
                $"Expected MessagePack string token, found {reader.NextMessagePackType}.");
        }

        var seq = reader.ReadStringSequence();
        if (seq.HasValue && seq.Value.Length > limits.MaxMessagePackStringBytes)
        {
            throw new BoundedInputException(
                DiagnosticCode.SizeLimitExceeded,
                stage,
                sourcePath,
                $"MessagePack string ({seq.Value.Length} bytes) exceeds the {limits.MaxMessagePackStringBytes}-byte limit.");
        }

        if (!seq.HasValue)
        {
            return string.Empty;
        }

        return seq.Value.IsSingleSegment
            ? System.Text.Encoding.UTF8.GetString(seq.Value.FirstSpan)
            : System.Text.Encoding.UTF8.GetString(System.Buffers.BuffersExtensions.ToArray(seq.Value));
    }

    private static int ReadInt32LittleEndian(Stream stream, DiagnosticStage stage, string sourcePath, CancellationToken cancellationToken)
    {
        var bytes = BoundedStreamReader.ReadExactBounded(stream, 4, 4, stage, sourcePath, cancellationToken);
        return BinaryPrimitives.ReadInt32LittleEndian(bytes);
    }

    private static long ReadInt64LittleEndian(Stream stream, DiagnosticStage stage, string sourcePath, CancellationToken cancellationToken)
    {
        var bytes = BoundedStreamReader.ReadExactBounded(stream, 8, 8, stage, sourcePath, cancellationToken);
        return BinaryPrimitives.ReadInt64LittleEndian(bytes);
    }

    private static HS2CardReadResult Failed(Diagnostic diagnostic) =>
        new(null, [diagnostic]);
}
