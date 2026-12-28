using System.Buffers;
using System.Collections.Immutable;
using System.Text;
using MessagePack;
using ZipModLens.Core.Domain;
using ZipModLens.Core.IO;

namespace ZipModLens.Core.Readers;

/// <summary>
/// Result of decoding a bounded <c>KKEx</c> v3 MessagePack payload and isolating the UAR plugin entry.
/// </summary>
public sealed record ExtendedSaveReadResult(
    bool IsSuccess,
    UarPresence UarPresence,
    string? MatchedPluginId,
    int? PluginVersion,
    ImmutableArray<byte[]> RawInfoRecords,
    ImmutableArray<Diagnostic> Diagnostics);

/// <summary>
/// Structurally decodes <c>KKEx</c> v3 <c>Dictionary&lt;string, PluginData&gt;</c> payloads using
/// <see cref="MessagePackReader"/>, safely skipping unrelated plugin blobs while isolating the
/// UniversalAutoResolver <c>info</c> binary record array.
/// </summary>
public static class ExtendedSaveReader
{
    public const string PrimaryUarPluginId = "com.bepis.sideloader.universalautoresolver";
    public const string LegacyUarPluginId = "EC.Core.Sideloader.UniversalAutoResolver";
    public const int SupportedUarPluginVersion = 0;

    /// <summary>
    /// Decodes an optional <c>KKEx</c> v3 byte slice and isolates UAR <c>info</c> binary records.
    /// </summary>
    public static ExtendedSaveReadResult ReadKkex(
        byte[]? kkexBytes,
        string sourcePath,
        InputLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);

        var activeLimits = limits ?? InputLimits.Default;
        activeLimits.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        if (kkexBytes is null)
        {
            return new ExtendedSaveReadResult(
                IsSuccess: true,
                UarPresence: UarPresence.NoUarData,
                MatchedPluginId: null,
                PluginVersion: null,
                RawInfoRecords: [],
                Diagnostics: []);
        }

        if (kkexBytes.Length == 0)
        {
            return Failed(new Diagnostic(
                DiagnosticCode.ParseError,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.ExtendedSave,
                "KKEx payload is empty."));
        }

        if (kkexBytes.Length > activeLimits.MaxKkexBlockBytes)
        {
            return Failed(new Diagnostic(
                DiagnosticCode.SizeLimitExceeded,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.ExtendedSave,
                $"KKEx payload ({kkexBytes.Length} bytes) exceeds the {activeLimits.MaxKkexBlockBytes}-byte limit."));
        }

        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        var reader = new MessagePackReader(kkexBytes);

        try
        {
            if (reader.NextMessagePackType != MessagePackType.Map)
            {
                return Failed(new Diagnostic(
                    DiagnosticCode.ParseError,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.ExtendedSave,
                    "KKEx root MessagePack value must be a map."));
            }

            BoundedMessagePackGuard.EnsureDepth(1, activeLimits, DiagnosticStage.ExtendedSave, sourcePath);
            var pluginCount = reader.ReadMapHeader();
            BoundedMessagePackGuard.EnsureCollectionCount(pluginCount, activeLimits, DiagnosticStage.ExtendedSave, sourcePath);

            var seenPrimary = false;
            var seenLegacy = false;
            string? matchedPluginId = null;
            int? matchedVersion = null;
            var presence = UarPresence.NoUarData;
            ImmutableArray<byte[]> rawInfoRecords = [];

            for (var i = 0; i < pluginCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (reader.NextMessagePackType != MessagePackType.String)
                {
                    BoundedMessagePackGuard.SkipBounded(ref reader, activeLimits, 1, DiagnosticStage.ExtendedSave, sourcePath, cancellationToken);
                    BoundedMessagePackGuard.SkipBounded(ref reader, activeLimits, 1, DiagnosticStage.ExtendedSave, sourcePath, cancellationToken);
                    continue;
                }

                var pluginId = ReadBoundedString(ref reader, activeLimits, DiagnosticStage.ExtendedSave, sourcePath);
                var isPrimary = string.Equals(pluginId, PrimaryUarPluginId, StringComparison.Ordinal);
                var isLegacy = !isPrimary && string.Equals(pluginId, LegacyUarPluginId, StringComparison.Ordinal);

                if (!isPrimary && !isLegacy)
                {
                    BoundedMessagePackGuard.SkipBounded(ref reader, activeLimits, 1, DiagnosticStage.ExtendedSave, sourcePath, cancellationToken);
                    continue;
                }

                if ((isPrimary && seenPrimary) || (isLegacy && seenLegacy))
                {
                    return Failed(new Diagnostic(
                        DiagnosticCode.AmbiguousUarPluginData,
                        DiagnosticSeverity.Error,
                        sourcePath,
                        DiagnosticStage.ExtendedSave,
                        $"KKEx map contains duplicate '{pluginId}' keys."));
                }

                if (isPrimary)
                {
                    seenPrimary = true;
                }
                else
                {
                    seenLegacy = true;
                }

                if (reader.NextMessagePackType == MessagePackType.Nil)
                {
                    reader.ReadNil();
                    continue;
                }

                if (matchedPluginId is not null)
                {
                    return Failed(new Diagnostic(
                        DiagnosticCode.AmbiguousUarPluginData,
                        DiagnosticSeverity.Error,
                        sourcePath,
                        DiagnosticStage.ExtendedSave,
                        $"KKEx map contains both '{PrimaryUarPluginId}' and legacy '{LegacyUarPluginId}' with non-null payloads."));
                }

                matchedPluginId = pluginId;
                if (isLegacy)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCode.LegacyUarKeyUsed,
                        DiagnosticSeverity.Info,
                        sourcePath,
                        DiagnosticStage.ExtendedSave,
                        $"Card uses legacy UAR ExtendedSave key '{LegacyUarPluginId}'."));
                }

                (matchedVersion, presence, rawInfoRecords) = ReadUarPluginData(
                    ref reader,
                    activeLimits,
                    sourcePath,
                    cancellationToken);
            }

            if (!reader.End)
            {
                return Failed(new Diagnostic(
                    DiagnosticCode.ParseError,
                    DiagnosticSeverity.Error,
                    sourcePath,
                    DiagnosticStage.ExtendedSave,
                    "KKEx payload contains unexpected trailing bytes after root map."));
            }

            return new ExtendedSaveReadResult(
                IsSuccess: true,
                UarPresence: presence,
                MatchedPluginId: matchedPluginId,
                PluginVersion: matchedVersion,
                RawInfoRecords: rawInfoRecords,
                Diagnostics: diagnostics.ToImmutable());
        }
        catch (BoundedInputException ex)
        {
            return Failed(ex.ToDiagnostic());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is MessagePackSerializationException or EndOfStreamException or InvalidOperationException or OverflowException or DecoderFallbackException)
        {
            return Failed(new Diagnostic(
                DiagnosticCode.ParseError,
                DiagnosticSeverity.Error,
                sourcePath,
                DiagnosticStage.ExtendedSave,
                $"Malformed KKEx MessagePack payload: {ex.Message}"));
        }
    }

    private static (int Version, UarPresence Presence, ImmutableArray<byte[]> Records) ReadUarPluginData(
        ref MessagePackReader reader,
        InputLimits limits,
        string sourcePath,
        CancellationToken cancellationToken)
    {
        if (reader.NextMessagePackType != MessagePackType.Array)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                DiagnosticStage.ExtendedSave,
                sourcePath,
                $"UAR PluginData must be a 2-element MessagePack array, found {reader.NextMessagePackType}.");
        }

        BoundedMessagePackGuard.EnsureDepth(2, limits, DiagnosticStage.ExtendedSave, sourcePath);
        var tupleLength = reader.ReadArrayHeader();
        if (tupleLength != 2)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                DiagnosticStage.ExtendedSave,
                sourcePath,
                $"UAR PluginData array must have 2 elements [version, data], found {tupleLength}.");
        }

        if (reader.NextMessagePackType != MessagePackType.Integer)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                DiagnosticStage.ExtendedSave,
                sourcePath,
                $"UAR PluginData version must be an integer, found {reader.NextMessagePackType}.");
        }

        var version = reader.ReadInt32();
        if (version != SupportedUarPluginVersion)
        {
            throw new BoundedInputException(
                DiagnosticCode.UnsupportedFormat,
                DiagnosticStage.ExtendedSave,
                sourcePath,
                $"Unsupported UAR PluginData version {version} (supported: {SupportedUarPluginVersion}).");
        }

        if (reader.NextMessagePackType == MessagePackType.Nil)
        {
            reader.ReadNil();
            return (version, UarPresence.NoUarData, []);
        }

        if (reader.NextMessagePackType != MessagePackType.Map)
        {
            throw new BoundedInputException(
                DiagnosticCode.ParseError,
                DiagnosticStage.ExtendedSave,
                sourcePath,
                $"UAR PluginData data payload must be a map or nil, found {reader.NextMessagePackType}.");
        }

        BoundedMessagePackGuard.EnsureDepth(3, limits, DiagnosticStage.ExtendedSave, sourcePath);
        var entryCount = reader.ReadMapHeader();
        BoundedMessagePackGuard.EnsureCollectionCount(entryCount, limits, DiagnosticStage.ExtendedSave, sourcePath);

        var seenInfo = false;
        var presence = UarPresence.NoUarData;
        var records = ImmutableArray.CreateBuilder<byte[]>();

        for (var i = 0; i < entryCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (reader.NextMessagePackType != MessagePackType.String)
            {
                BoundedMessagePackGuard.SkipBounded(ref reader, limits, 3, DiagnosticStage.ExtendedSave, sourcePath, cancellationToken);
                BoundedMessagePackGuard.SkipBounded(ref reader, limits, 3, DiagnosticStage.ExtendedSave, sourcePath, cancellationToken);
                continue;
            }

            var key = ReadBoundedString(ref reader, limits, DiagnosticStage.ExtendedSave, sourcePath);
            if (!string.Equals(key, "info", StringComparison.Ordinal))
            {
                BoundedMessagePackGuard.SkipBounded(ref reader, limits, 3, DiagnosticStage.ExtendedSave, sourcePath, cancellationToken);
                continue;
            }

            if (seenInfo)
            {
                throw new BoundedInputException(
                    DiagnosticCode.ParseError,
                    DiagnosticStage.ExtendedSave,
                    sourcePath,
                    "UAR PluginData contains duplicate 'info' keys.");
            }

            seenInfo = true;

            if (reader.NextMessagePackType == MessagePackType.Nil)
            {
                reader.ReadNil();
                presence = UarPresence.NoUarData;
                continue;
            }

            if (reader.NextMessagePackType != MessagePackType.Array)
            {
                throw new BoundedInputException(
                    DiagnosticCode.ParseError,
                    DiagnosticStage.ExtendedSave,
                    sourcePath,
                    $"UAR 'info' value must be a MessagePack array, found {reader.NextMessagePackType}.");
            }

            BoundedMessagePackGuard.EnsureDepth(4, limits, DiagnosticStage.ExtendedSave, sourcePath);
            var infoCount = reader.ReadArrayHeader();
            BoundedMessagePackGuard.EnsureCollectionCount(infoCount, limits, DiagnosticStage.ExtendedSave, sourcePath);

            if (infoCount == 0)
            {
                presence = UarPresence.EmptyInfoArray;
                continue;
            }

            presence = UarPresence.Present;
            for (var j = 0; j < infoCount; j++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.NextMessagePackType != MessagePackType.Binary)
                {
                    throw new BoundedInputException(
                        DiagnosticCode.ParseError,
                        DiagnosticStage.ExtendedSave,
                        sourcePath,
                        $"UAR 'info[{j}]' must be a MessagePack binary blob, found {reader.NextMessagePackType}.");
                }

                var binSeq = reader.ReadBytes();
                if (!binSeq.HasValue)
                {
                    throw new BoundedInputException(
                        DiagnosticCode.ParseError,
                        DiagnosticStage.ExtendedSave,
                        sourcePath,
                        $"UAR 'info[{j}]' binary blob is null.");
                }

                if (binSeq.Value.Length > limits.MaxMessagePackBinaryBytes)
                {
                    throw new BoundedInputException(
                        DiagnosticCode.SizeLimitExceeded,
                        DiagnosticStage.ExtendedSave,
                        sourcePath,
                        $"UAR 'info[{j}]' binary blob ({binSeq.Value.Length} bytes) exceeds the {limits.MaxMessagePackBinaryBytes}-byte limit.");
                }

                records.Add(binSeq.Value.ToArray());
            }
        }

        return (version, presence, records.ToImmutable());
    }

    private static string ReadBoundedString(
        ref MessagePackReader reader,
        InputLimits limits,
        DiagnosticStage stage,
        string sourcePath)
    {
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

    private static ExtendedSaveReadResult Failed(Diagnostic diagnostic) =>
        new(
            IsSuccess: false,
            UarPresence: UarPresence.NoUarData,
            MatchedPluginId: null,
            PluginVersion: null,
            RawInfoRecords: [],
            Diagnostics: [diagnostic]);
}
