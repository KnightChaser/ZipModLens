using System.Buffers;
using System.Text;
using System.Xml;
using MessagePack;
using ZipModLens.Core.Domain;
using ZipModLens.Core.IO;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class BoundedInputTests
{
    [Fact]
    public void CheckedOffset_SubRange_ValidatesExactBoundaryAndRejectsOverflowOrNegative()
    {
        Assert.True(CheckedOffset.TryValidateSubRange(0, 100, 100, out var end));
        Assert.Equal(100, end);

        Assert.False(CheckedOffset.TryValidateSubRange(0, 101, 100, out _));
        Assert.False(CheckedOffset.TryValidateSubRange(-1, 10, 100, out _));
        Assert.False(CheckedOffset.TryValidateSubRange(10, -1, 100, out _));
        Assert.False(CheckedOffset.TryValidateSubRange(long.MaxValue, 1, long.MaxValue, out _));
    }

    [Fact]
    public void CheckedOffset_AbsoluteRange_ValidatesExactBoundaryAndRejectsOverflow()
    {
        Assert.True(CheckedOffset.TryValidateAbsoluteRange(127261, 20550, 1664517, 1812328, out var start, out var end));
        Assert.Equal(147811, start);
        Assert.Equal(1812328, end);

        Assert.False(CheckedOffset.TryValidateAbsoluteRange(127261, 20550, 1664518, 1812328, out _, out _));
        Assert.False(CheckedOffset.TryValidateAbsoluteRange(long.MaxValue - 5, 10, 1, long.MaxValue, out _, out _));
        Assert.False(CheckedOffset.TryValidateAbsoluteRange(10, long.MaxValue - 5, 10, long.MaxValue, out _, out _));
    }

    [Fact]
    public void ReadToArrayBounded_PassesAtExactLimitAndFailsAtLimitPlusOne()
    {
        const int limit = 64;
        using var atLimit = new MemoryStream(new byte[limit]);
        var data = BoundedStreamReader.ReadToArrayBounded(atLimit, limit, DiagnosticStage.Archive, "test.zipmod");
        Assert.Equal(limit, data.Length);

        using var overLimit = new MemoryStream(new byte[limit + 1]);
        var ex = Assert.Throws<BoundedInputException>(() =>
            BoundedStreamReader.ReadToArrayBounded(overLimit, limit, DiagnosticStage.Archive, "test.zipmod"));

        Assert.Equal(DiagnosticCode.SizeLimitExceeded, ex.Code);
        Assert.Equal(DiagnosticStage.Archive, ex.Stage);
    }

    [Fact]
    public void ReadToArrayBounded_RespectsCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        using var stream = new MemoryStream(new byte[32]);
        Assert.Throws<OperationCanceledException>(() =>
            BoundedStreamReader.ReadToArrayBounded(stream, 64, DiagnosticStage.Archive, "test.zipmod", cts.Token));
    }

    [Fact]
    public void ReadExactBounded_ChecksLimitAndRemainingBytesBeforeAllocation()
    {
        using var stream = new MemoryStream(new byte[16]);

        var ok = BoundedStreamReader.ReadExactBounded(stream, 16, 16, DiagnosticStage.CardEnvelope, "card.png");
        Assert.Equal(16, ok.Length);

        stream.Position = 0;
        var overLimit = Assert.Throws<BoundedInputException>(() =>
            BoundedStreamReader.ReadExactBounded(stream, 17, 16, DiagnosticStage.CardEnvelope, "card.png"));
        Assert.Equal(DiagnosticCode.SizeLimitExceeded, overLimit.Code);

        stream.Position = 8;
        var overRemaining = Assert.Throws<BoundedInputException>(() =>
            BoundedStreamReader.ReadExactBounded(stream, 9, 64, DiagnosticStage.CardEnvelope, "card.png"));
        Assert.Equal(DiagnosticCode.ParseError, overRemaining.Code);
        Assert.Equal(8, overRemaining.Offset);
    }

    [Fact]
    public void Read7BitEncodedString_ParsesValidMarkerAndEnforcesExactLimit()
    {
        const string marker = "【AIS_Chara】";
        var utf8Bytes = Encoding.UTF8.GetBytes(marker);
        Assert.Equal(15, utf8Bytes.Length);

        using var ms = new MemoryStream();
        using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            bw.Write(marker);
        }

        ms.Position = 0;
        var parsed = BoundedStreamReader.Read7BitEncodedString(ms, maxBytes: 15, DiagnosticStage.CardEnvelope, "card.png");
        Assert.Equal(marker, parsed);

        ms.Position = 0;
        var ex = Assert.Throws<BoundedInputException>(() =>
            BoundedStreamReader.Read7BitEncodedString(ms, maxBytes: 14, DiagnosticStage.CardEnvelope, "card.png"));
        Assert.Equal(DiagnosticCode.SizeLimitExceeded, ex.Code);
    }

    [Fact]
    public void Read7BitEncodedString_RejectsOverflowingLeb128Length()
    {
        using var ms = new MemoryStream([0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);

        var ex = Assert.Throws<BoundedInputException>(() =>
            BoundedStreamReader.Read7BitEncodedString(ms, maxBytes: 1024, DiagnosticStage.CardEnvelope, "card.png"));

        Assert.Equal(DiagnosticCode.ParseError, ex.Code);
    }

    [Fact]
    public void CreateRestrictedXmlReader_ProhibitsDtdAndEnforcesCharacterLimit()
    {
        var limits = InputLimits.Default with { MaxXmlCharacters = 64 };

        using var validStream = new MemoryStream(Encoding.UTF8.GetBytes("<manifest><guid>ok</guid></manifest>"));
        using (var validReader = BoundedStreamReader.CreateRestrictedXmlReader(validStream, limits))
        {
            while (validReader.Read()) { }
        }

        using var dtdStream = new MemoryStream(Encoding.UTF8.GetBytes("<!DOCTYPE a [<!ENTITY x \"y\">]><manifest/>"));
        Assert.Throws<XmlException>(() =>
        {
            using var reader = BoundedStreamReader.CreateRestrictedXmlReader(dtdStream, limits);
            while (reader.Read()) { }
        });

        var oversizedXml = "<manifest><guid>" + new string('a', 100) + "</guid></manifest>";
        using var overStream = new MemoryStream(Encoding.UTF8.GetBytes(oversizedXml));
        Assert.Throws<XmlException>(() =>
        {
            using var reader = BoundedStreamReader.CreateRestrictedXmlReader(overStream, limits);
            while (reader.Read()) { }
        });
    }

    [Fact]
    public void BoundedMessagePackGuard_EnforcesExactDepthBoundary()
    {
        var limits = InputLimits.Default with { MaxMessagePackDepth = 3 };

        var depth3Bytes = BuildNestedArrays(depth: 3);
        var okReader = new MessagePackReader(depth3Bytes);
        BoundedMessagePackGuard.SkipBounded(ref okReader, limits, 0, DiagnosticStage.ExtendedSave, "card.png");
        Assert.True(okReader.End);

        var depth4Bytes = BuildNestedArrays(depth: 4);
        var ex = Assert.Throws<BoundedInputException>(() =>
        {
            var reader = new MessagePackReader(depth4Bytes);
            BoundedMessagePackGuard.SkipBounded(ref reader, limits, 0, DiagnosticStage.ExtendedSave, "card.png");
        });
        Assert.Equal(DiagnosticCode.DepthLimitExceeded, ex.Code);
    }

    [Fact]
    public void BoundedMessagePackGuard_EnforcesExactCollectionCountBoundary()
    {
        var limits = InputLimits.Default with { MaxMessagePackCollectionCount = 4 };

        var okBytes = BuildIntArray(count: 4);
        var okReader = new MessagePackReader(okBytes);
        BoundedMessagePackGuard.SkipBounded(ref okReader, limits, 0, DiagnosticStage.ExtendedSave, "card.png");
        Assert.True(okReader.End);

        var overBytes = BuildIntArray(count: 5);
        var ex = Assert.Throws<BoundedInputException>(() =>
        {
            var reader = new MessagePackReader(overBytes);
            BoundedMessagePackGuard.SkipBounded(ref reader, limits, 0, DiagnosticStage.ExtendedSave, "card.png");
        });
        Assert.Equal(DiagnosticCode.CollectionLimitExceeded, ex.Code);
    }

    [Fact]
    public void BoundedMessagePackGuard_EnforcesExactStringAndBinarySizeBoundaries()
    {
        var limits = InputLimits.Default with
        {
            MaxMessagePackStringBytes = 8,
            MaxMessagePackBinaryBytes = 8
        };

        var okStr = BuildSingleString(new string('x', 8));
        var okStrReader = new MessagePackReader(okStr);
        BoundedMessagePackGuard.SkipBounded(ref okStrReader, limits, 0, DiagnosticStage.ExtendedSave, "card.png");
        Assert.True(okStrReader.End);

        var overStr = BuildSingleString(new string('x', 9));
        var strEx = Assert.Throws<BoundedInputException>(() =>
        {
            var reader = new MessagePackReader(overStr);
            BoundedMessagePackGuard.SkipBounded(ref reader, limits, 0, DiagnosticStage.ExtendedSave, "card.png");
        });
        Assert.Equal(DiagnosticCode.SizeLimitExceeded, strEx.Code);

        var okBin = BuildSingleBinary(new byte[8]);
        var okBinReader = new MessagePackReader(okBin);
        BoundedMessagePackGuard.SkipBounded(ref okBinReader, limits, 0, DiagnosticStage.ExtendedSave, "card.png");
        Assert.True(okBinReader.End);

        var overBin = BuildSingleBinary(new byte[9]);
        var binEx = Assert.Throws<BoundedInputException>(() =>
        {
            var reader = new MessagePackReader(overBin);
            BoundedMessagePackGuard.SkipBounded(ref reader, limits, 0, DiagnosticStage.ExtendedSave, "card.png");
        });
        Assert.Equal(DiagnosticCode.SizeLimitExceeded, binEx.Code);
    }

    private static byte[] BuildNestedArrays(int depth)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);
        for (var i = 0; i < depth; i++)
        {
            writer.WriteArrayHeader(1);
        }

        writer.WriteInt32(42);
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] BuildIntArray(int count)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);
        writer.WriteArrayHeader(count);
        for (var i = 0; i < count; i++)
        {
            writer.WriteInt32(i);
        }

        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] BuildSingleString(string value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);
        writer.Write(value);
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] BuildSingleBinary(byte[] value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);
        writer.Write(value);
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }
}
