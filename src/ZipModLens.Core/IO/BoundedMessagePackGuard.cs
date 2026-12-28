using MessagePack;
using ZipModLens.Core.Domain;

namespace ZipModLens.Core.IO;

/// <summary>
/// Structural bounds enforcement for <see cref="MessagePackReader"/>,
/// including safe skipping of untrusted nested payloads without unbounded recursion or allocation.
/// </summary>
public static class BoundedMessagePackGuard
{
    /// <summary>
    /// Validates that <paramref name="depth"/> does not exceed <see cref="InputLimits.MaxMessagePackDepth"/>.
    /// </summary>
    public static void EnsureDepth(
        int depth,
        InputLimits limits,
        DiagnosticStage stage,
        string sourcePath)
    {
        if (depth > limits.MaxMessagePackDepth)
        {
            throw new BoundedInputException(
                DiagnosticCode.DepthLimitExceeded,
                stage,
                sourcePath,
                $"MessagePack nesting depth {depth} exceeds the limit of {limits.MaxMessagePackDepth}.");
        }
    }

    /// <summary>
    /// Validates that <paramref name="count"/> does not exceed <see cref="InputLimits.MaxMessagePackCollectionCount"/>.
    /// </summary>
    public static void EnsureCollectionCount(
        int count,
        InputLimits limits,
        DiagnosticStage stage,
        string sourcePath)
    {
        if (count < 0 || count > limits.MaxMessagePackCollectionCount)
        {
            throw new BoundedInputException(
                DiagnosticCode.CollectionLimitExceeded,
                stage,
                sourcePath,
                $"MessagePack collection count {count} exceeds the limit of {limits.MaxMessagePackCollectionCount}.");
        }
    }

    /// <summary>
    /// Skips one complete MessagePack value while enforcing depth, collection count, string length,
    /// binary length, and cancellation limits.
    /// </summary>
    public static void SkipBounded(
        ref MessagePackReader reader,
        InputLimits limits,
        int currentDepth,
        DiagnosticStage stage,
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(limits);
        cancellationToken.ThrowIfCancellationRequested();

        if (reader.End)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                stage,
                sourcePath,
                "Unexpected end of MessagePack buffer while skipping value.");
        }

        MessagePackType nextType;
        try
        {
            nextType = reader.NextMessagePackType;
        }
        catch (MessagePackSerializationException ex)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                stage,
                sourcePath,
                "Invalid MessagePack token header.",
                innerException: ex);
        }

        try
        {
            switch (nextType)
            {
                case MessagePackType.Nil:
                    reader.ReadNil();
                    return;

                case MessagePackType.Boolean:
                    _ = reader.ReadBoolean();
                    return;

                case MessagePackType.Integer:
                    SkipInteger(ref reader);
                    return;

                case MessagePackType.Float:
                    _ = reader.ReadDouble();
                    return;

                case MessagePackType.String:
                {
                    var strSeq = reader.ReadStringSequence();
                    if (strSeq.HasValue && strSeq.Value.Length > limits.MaxMessagePackStringBytes)
                    {
                        throw new BoundedInputException(
                            DiagnosticCode.SizeLimitExceeded,
                            stage,
                            sourcePath,
                            $"MessagePack string ({strSeq.Value.Length} bytes) exceeds the {limits.MaxMessagePackStringBytes}-byte limit.");
                    }

                    return;
                }

                case MessagePackType.Binary:
                {
                    var binSeq = reader.ReadBytes();
                    if (binSeq.HasValue && binSeq.Value.Length > limits.MaxMessagePackBinaryBytes)
                    {
                        throw new BoundedInputException(
                            DiagnosticCode.SizeLimitExceeded,
                            stage,
                            sourcePath,
                            $"MessagePack binary payload ({binSeq.Value.Length} bytes) exceeds the {limits.MaxMessagePackBinaryBytes}-byte limit.");
                    }

                    return;
                }

                case MessagePackType.Extension:
                {
                    var header = reader.ReadExtensionFormatHeader();
                    if (header.Length > limits.MaxMessagePackBinaryBytes)
                    {
                        throw new BoundedInputException(
                            DiagnosticCode.SizeLimitExceeded,
                            stage,
                            sourcePath,
                            $"MessagePack extension payload ({header.Length} bytes) exceeds the {limits.MaxMessagePackBinaryBytes}-byte limit.");
                    }

                    _ = reader.ReadRaw(header.Length);
                    return;
                }

                case MessagePackType.Array:
                {
                    var nextDepth = currentDepth + 1;
                    EnsureDepth(nextDepth, limits, stage, sourcePath);
                    var count = reader.ReadArrayHeader();
                    EnsureCollectionCount(count, limits, stage, sourcePath);

                    for (var i = 0; i < count; i++)
                    {
                        SkipBounded(ref reader, limits, nextDepth, stage, sourcePath, cancellationToken);
                    }

                    return;
                }

                case MessagePackType.Map:
                {
                    var nextDepth = currentDepth + 1;
                    EnsureDepth(nextDepth, limits, stage, sourcePath);
                    var count = reader.ReadMapHeader();
                    EnsureCollectionCount(count, limits, stage, sourcePath);

                    for (var i = 0; i < count; i++)
                    {
                        SkipBounded(ref reader, limits, nextDepth, stage, sourcePath, cancellationToken);
                        SkipBounded(ref reader, limits, nextDepth, stage, sourcePath, cancellationToken);
                    }

                    return;
                }

                default:
                    throw new BoundedInputException(
                        DiagnosticCode.ParseError,
                        stage,
                        sourcePath,
                        $"Unsupported MessagePack token type: {nextType}.");
            }
        }
        catch (BoundedInputException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is MessagePackSerializationException or EndOfStreamException or InvalidOperationException or OverflowException)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                stage,
                sourcePath,
                $"Malformed MessagePack payload: {ex.Message}",
                innerException: ex);
        }
    }

    private static void SkipInteger(ref MessagePackReader reader)
    {
        var code = reader.NextCode;
        if (code == MessagePackCode.UInt64)
        {
            _ = reader.ReadUInt64();
        }
        else
        {
            _ = reader.ReadInt64();
        }
    }
}
