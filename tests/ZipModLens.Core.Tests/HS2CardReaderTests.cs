using ZipModLens.Core.Domain;
using ZipModLens.Core.Readers;
using ZipModLens.Core.Tests.Fixtures;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class HS2CardReaderTests
{
    [Fact]
    public void ReadStream_VariableLengthEnvelopeAndReorderedBlocks_LocatesKkexAndHs2Origin()
    {
        var kkexPayload = new byte[] { 0x80 }; // Empty MessagePack map {}
        var cardBytes = SyntheticCardBuilder.BuildHs2Card(
            [
                ("KKEx", "3", kkexPayload),
                ("Parameter", "0.0.5", [1, 2, 3]),
                ("Parameter2", "0.0.0", [4, 5, 6])
            ],
            userId: "short-uid",
            dataId: "a-much-longer-data-id-that-is-not-36-chars-long-0123456789",
            reverseDirectoryOrder: true);

        using var ms = new MemoryStream(cardBytes);
        var result = HS2CardReader.ReadStream(ms, "chara/hs2.png");

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Diagnostics);
        var env = result.Envelope!;
        Assert.Equal("【AIS_Chara】", env.Marker);
        Assert.Equal("1.0.0", env.LoadVersion);
        Assert.Equal("short-uid", env.UserId);
        Assert.Equal(CardOriginEvidence.HoneySelect2BlocksPresent, env.OriginEvidence);
        Assert.NotNull(env.KkexBlock);
        Assert.Equal(kkexPayload, env.KkexBytes);
    }

    [Fact]
    public void ReadStream_AiShoujoBlocksWithoutParameter2_ReportsAiOriginAndTrailingWarning()
    {
        var cardBytes = SyntheticCardBuilder.BuildHs2Card(
            [("Parameter", "0.0.5", [1, 2, 3])],
            trailingBytesAfterPayload: [0xDE, 0xAD, 0xBE, 0xEF]);

        using var ms = new MemoryStream(cardBytes);
        var result = HS2CardReader.ReadStream(ms, "chara/ai.png");

        Assert.True(result.IsSuccess);
        Assert.Equal(CardOriginEvidence.AiShoujoOnly, result.Envelope!.OriginEvidence);
        Assert.Null(result.Envelope.KkexBlock);
        Assert.Null(result.Envelope.KkexBytes);
        var warn = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.TrailingDataAfterPayload, warn.Code);
        Assert.Equal(DiagnosticSeverity.Warning, warn.Severity);
    }

    [Theory]
    [InlineData("【AIS_Clothes】", "1.0.0", DiagnosticCode.UnsupportedFormat)]
    [InlineData("【KoiKatuChara】", "1.0.0", DiagnosticCode.UnsupportedFormat)]
    [InlineData("【AIS_Chara】", "99.0.0", DiagnosticCode.UnsupportedFormat)]
    [InlineData("【AIS_Chara】", "not-a-version", DiagnosticCode.ParseError)]
    public void ReadStream_UnsupportedMarkerOrVersion_ReturnsExpectedDiagnostic(
        string marker,
        string version,
        DiagnosticCode expectedCode)
    {
        var cardBytes = SyntheticCardBuilder.BuildHs2Card(
            [("Parameter", "0.0.5", [1])],
            marker: marker,
            loadVersion: version);

        using var ms = new MemoryStream(cardBytes);
        var result = HS2CardReader.ReadStream(ms, "chara/bad.png");

        Assert.False(result.IsSuccess);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(expectedCode, diag.Code);
    }

    [Fact]
    public void ReadStream_OutOfBoundsOrOverflowingBlockInterval_ReturnsInvalidBlockInterval()
    {
        var cardBytes = SyntheticCardBuilder.BuildHs2CardFromRawDirectory(
            [new BlockDescriptor("Parameter", "0.0.5", 10, 50)],
            dataRegion: new byte[20]);

        using var ms = new MemoryStream(cardBytes);
        var result = HS2CardReader.ReadStream(ms, "chara/oob.png");

        Assert.False(result.IsSuccess);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.InvalidBlockInterval, diag.Code);
    }

    [Fact]
    public void ReadStream_OverlappingNonemptyBlocks_ReturnsOverlappingBlocks()
    {
        var cardBytes = SyntheticCardBuilder.BuildHs2CardFromRawDirectory(
            [
                new BlockDescriptor("Custom", "0.0.0", 0, 12),
                new BlockDescriptor("Parameter", "0.0.5", 10, 10)
            ],
            dataRegion: new byte[30]);

        using var ms = new MemoryStream(cardBytes);
        var result = HS2CardReader.ReadStream(ms, "chara/overlap.png");

        Assert.False(result.IsSuccess);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.OverlappingBlocks, diag.Code);
    }

    [Fact]
    public void ReadStream_DuplicateKkexDescriptors_ReturnsDuplicateKkexDescriptor()
    {
        var cardBytes = SyntheticCardBuilder.BuildHs2Card(
            [
                ("KKEx", "3", [0x80]),
                ("KKEx", "3", [0x80])
            ]);

        using var ms = new MemoryStream(cardBytes);
        var result = HS2CardReader.ReadStream(ms, "chara/dup_kkex.png");

        Assert.False(result.IsSuccess);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.DuplicateKkexDescriptor, diag.Code);
    }

    [Fact]
    public void ReadStream_UnsupportedKkexVersion_ReturnsUnsupportedKkexVersion()
    {
        var cardBytes = SyntheticCardBuilder.BuildHs2Card(
            [("KKEx", "2", [0x80])]);

        using var ms = new MemoryStream(cardBytes);
        var result = HS2CardReader.ReadStream(ms, "chara/kkex_v2.png");

        Assert.False(result.IsSuccess);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.UnsupportedKkexVersion, diag.Code);
    }
}
