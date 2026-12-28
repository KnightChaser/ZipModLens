using System.Buffers;
using System.Collections.Immutable;
using System.Text;
using MessagePack;
using ZipModLens.Core.Domain;
using ZipModLens.Core.IO;

namespace ZipModLens.Core.Readers;

/// <summary>
/// Result of decoding nested UniversalAutoResolver <c>ResolveInfo</c> binary records.
/// </summary>
public sealed record UarReadResult(
    ImmutableArray<ResourceReference> References,
    bool IsComplete,
    ImmutableArray<Diagnostic> Diagnostics);

/// <summary>
/// Decodes nested MessagePack <c>ResolveInfo</c> blobs from a UAR <c>info</c> array
/// into immutable <see cref="ResourceReference"/> records while preserving order and diagnosing malformed entries.
/// </summary>
public static class UarReader
{
    /// <summary>
    /// Decodes each raw <c>ResolveInfo</c> binary blob in order.
    /// Any malformed record marks <see cref="UarReadResult.IsComplete"/> as <see langword="false"/>
    /// rather than silently dropping the entry.
    /// </summary>
    public static UarReadResult ReadRecords(
        IReadOnlyList<byte[]> rawInfoRecords,
        string sourcePath,
        InputLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rawInfoRecords);
        ArgumentNullException.ThrowIfNull(sourcePath);

        var activeLimits = limits ?? InputLimits.Default;
        activeLimits.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        var references = ImmutableArray.CreateBuilder<ResourceReference>(rawInfoRecords.Count);
        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        var isComplete = true;

        for (var ordinal = 0; ordinal < rawInfoRecords.Count; ordinal++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rawBlob = rawInfoRecords[ordinal];

            if (rawBlob is null || rawBlob.Length == 0)
            {
                isComplete = false;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCode.ParseError,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.UniversalAutoResolver,
                    $"UAR record at ordinal {ordinal} is empty."));
                continue;
            }

            try
            {
                var reference = DecodeSingleRecord(rawBlob, ordinal, activeLimits, sourcePath, cancellationToken);
                references.Add(reference);
            }
            catch (BoundedInputException ex)
            {
                isComplete = false;
                diagnostics.Add(ex.ToDiagnostic());
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is MessagePackSerializationException or EndOfStreamException or InvalidOperationException or OverflowException or DecoderFallbackException)
            {
                isComplete = false;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCode.ParseError,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.UniversalAutoResolver,
                    $"Malformed UAR ResolveInfo at ordinal {ordinal}: {ex.Message}"));
            }
        }

        return new UarReadResult(references.ToImmutable(), isComplete, diagnostics.ToImmutable());
    }

    private static ResourceReference DecodeSingleRecord(
        byte[] rawBlob,
        int ordinal,
        InputLimits limits,
        string sourcePath,
        CancellationToken cancellationToken)
    {
        var reader = new MessagePackReader(rawBlob);

        if (reader.NextMessagePackType != MessagePackType.Map)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                DiagnosticStage.UniversalAutoResolver,
                sourcePath,
                $"UAR ResolveInfo at ordinal {ordinal} must be a MessagePack map, found {reader.NextMessagePackType}.");
        }

        BoundedMessagePackGuard.EnsureDepth(1, limits, DiagnosticStage.UniversalAutoResolver, sourcePath);
        var fieldCount = reader.ReadMapHeader();
        BoundedMessagePackGuard.EnsureCollectionCount(fieldCount, limits, DiagnosticStage.UniversalAutoResolver, sourcePath);

        string? rawModId = null;
        var seenModId = false;
        int? slot = null;
        int? categoryNo = null;
        int? localSlot = null;
        var seenLocalSlot = false;
        string? property = null;
        var seenProperty = false;

        for (var i = 0; i < fieldCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (reader.NextMessagePackType != MessagePackType.String)
            {
                BoundedMessagePackGuard.SkipBounded(ref reader, limits, 1, DiagnosticStage.UniversalAutoResolver, sourcePath, cancellationToken);
                BoundedMessagePackGuard.SkipBounded(ref reader, limits, 1, DiagnosticStage.UniversalAutoResolver, sourcePath, cancellationToken);
                continue;
            }

            var key = ReadBoundedString(ref reader, limits, DiagnosticStage.UniversalAutoResolver, sourcePath);
            switch (key)
            {
                case "ModID":
                    if (seenModId)
                    {
                        throw DuplicateKey(sourcePath, ordinal, "ModID");
                    }

                    seenModId = true;
                    rawModId = ReadNullableBoundedString(ref reader, limits, DiagnosticStage.UniversalAutoResolver, sourcePath);
                    break;

                case "Slot":
                    if (slot.HasValue)
                    {
                        throw DuplicateKey(sourcePath, ordinal, "Slot");
                    }

                    slot = ReadRequiredInt32(ref reader, sourcePath, ordinal, "Slot");
                    break;

                case "CategoryNo":
                    if (categoryNo.HasValue)
                    {
                        throw DuplicateKey(sourcePath, ordinal, "CategoryNo");
                    }

                    categoryNo = ReadRequiredInt32(ref reader, sourcePath, ordinal, "CategoryNo");
                    break;

                case "LocalSlot":
                    if (seenLocalSlot)
                    {
                        throw DuplicateKey(sourcePath, ordinal, "LocalSlot");
                    }

                    seenLocalSlot = true;
                    if (reader.NextMessagePackType == MessagePackType.Nil)
                    {
                        reader.ReadNil();
                        localSlot = null;
                    }
                    else
                    {
                        localSlot = ReadRequiredInt32(ref reader, sourcePath, ordinal, "LocalSlot");
                    }

                    break;

                case "Property":
                    if (seenProperty)
                    {
                        throw DuplicateKey(sourcePath, ordinal, "Property");
                    }

                    seenProperty = true;
                    property = ReadNullableBoundedString(ref reader, limits, DiagnosticStage.UniversalAutoResolver, sourcePath);
                    break;

                default:
                    // Optional metadata such as Author, Website, Name, or future fields.
                    BoundedMessagePackGuard.SkipBounded(ref reader, limits, 1, DiagnosticStage.UniversalAutoResolver, sourcePath, cancellationToken);
                    break;
            }
        }

        if (!reader.End)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                DiagnosticStage.UniversalAutoResolver,
                sourcePath,
                $"UAR ResolveInfo at ordinal {ordinal} contains unexpected trailing bytes.");
        }

        if (!ModGuidRules.TryNormalize(rawModId, out var normalizedModId))
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                DiagnosticStage.UniversalAutoResolver,
                sourcePath,
                $"UAR ResolveInfo at ordinal {ordinal} is missing a non-empty ModID.");
        }

        if (!slot.HasValue)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                DiagnosticStage.UniversalAutoResolver,
                sourcePath,
                $"UAR ResolveInfo at ordinal {ordinal} is missing required integer field 'Slot'.");
        }

        if (!categoryNo.HasValue)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                DiagnosticStage.UniversalAutoResolver,
                sourcePath,
                $"UAR ResolveInfo at ordinal {ordinal} is missing required integer field 'CategoryNo'.");
        }

        return new ResourceReference(
            RawModId: rawModId!,
            NormalizedModId: normalizedModId,
            CategoryNo: categoryNo.Value,
            Slot: slot.Value,
            LocalSlot: localSlot,
            Property: property,
            SourceOrdinal: ordinal);
    }

    private static int ReadRequiredInt32(ref MessagePackReader reader, string sourcePath, int ordinal, string fieldName)
    {
        if (reader.NextMessagePackType != MessagePackType.Integer)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                DiagnosticStage.UniversalAutoResolver,
                sourcePath,
                $"UAR ResolveInfo at ordinal {ordinal} field '{fieldName}' must be an integer, found {reader.NextMessagePackType}.");
        }

        return reader.ReadInt32();
    }

    private static string? ReadNullableBoundedString(
        ref MessagePackReader reader,
        InputLimits limits,
        DiagnosticStage stage,
        string sourcePath)
    {
        if (reader.NextMessagePackType == MessagePackType.Nil)
        {
            reader.ReadNil();
            return null;
        }

        return ReadBoundedString(ref reader, limits, stage, sourcePath);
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
            ? Encoding.UTF8.GetString(seq.Value.FirstSpan)
            : Encoding.UTF8.GetString(seq.Value.ToArray());
    }

    private static BoundedInputException DuplicateKey(string sourcePath, int ordinal, string key) =>
        new(
            DiagnosticCode.ParseError,
            DiagnosticStage.UniversalAutoResolver,
            sourcePath,
            $"UAR ResolveInfo at ordinal {ordinal} contains duplicate '{key}' key.");
}
