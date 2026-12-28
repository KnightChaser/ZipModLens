using System.Text;
using ZipModLens.Core.Domain;
using ZipModLens.Core.IO;
using ZipModLens.Core.Readers;
using ZipModLens.Core.Tests.Fixtures;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class PngReaderTests
{
    [Fact]
    public void FindPostIendOffset_ValidPngWithTrailingPayload_ReturnsExactBoundary()
    {
        var png = SyntheticCardBuilder.BuildMinimalPng();
        var trailing = Encoding.ASCII.GetBytes("ENVELOPE");
        var combined = png.Concat(trailing).ToArray();

        using var ms = new MemoryStream(combined);
        var result = PngReader.FindPostIendOffset(ms, "chara/card.png");

        Assert.True(result.IsValidPng);
        Assert.True(result.HasTrailingPayload);
        Assert.Equal(png.Length, result.PostIendOffset);
        Assert.Null(result.Diagnostic);
    }

    [Fact]
    public void FindPostIendOffset_EmbeddedIendBytesInsideTextChunk_SkipsTextAndFindsRealIend()
    {
        var pngWithEmbeddedIend = SyntheticCardBuilder.BuildMinimalPng(
            ("tEXt", SyntheticCardBuilder.IendChunkBytes));
        var combined = pngWithEmbeddedIend.Concat(new byte[] { 1, 2, 3, 4 }).ToArray();

        using var ms = new MemoryStream(combined);
        var result = PngReader.FindPostIendOffset(ms, "chara/embedded_iend.png");

        Assert.True(result.IsValidPng);
        Assert.True(result.HasTrailingPayload);
        Assert.Equal(pngWithEmbeddedIend.Length, result.PostIendOffset);
    }

    [Fact]
    public void FindPostIendOffset_ImageOnlyPng_ReportsValidWithNoTrailingPayload()
    {
        var png = SyntheticCardBuilder.BuildMinimalPng();

        using var ms = new MemoryStream(png);
        var result = PngReader.FindPostIendOffset(ms, "chara/image_only.png");

        Assert.True(result.IsValidPng);
        Assert.False(result.HasTrailingPayload);
        Assert.Equal(png.Length, result.PostIendOffset);
    }

    [Fact]
    public void FindPostIendOffset_TruncatedChunkOrMissingIend_ReturnsParseError()
    {
        var png = SyntheticCardBuilder.BuildMinimalPng();
        var truncated = png[..^4];

        using var ms = new MemoryStream(truncated);
        var result = PngReader.FindPostIendOffset(ms, "chara/truncated.png");

        Assert.False(result.IsValidPng);
        Assert.NotNull(result.Diagnostic);
        Assert.Equal(DiagnosticCode.ParseError, result.Diagnostic!.Code);
    }

    [Fact]
    public void FindPostIendOffset_NonZeroIendLengthOrBadIendCrc_ReturnsParseError()
    {
        using var badLength = new MemoryStream();
        badLength.Write(SyntheticCardBuilder.PngSignature);
        SyntheticCardBuilder.WriteChunk(badLength, "IEND", new byte[4], [0xAE, 0x42, 0x60, 0x82]);
        badLength.Position = 0;

        var badLengthResult = PngReader.FindPostIendOffset(badLength, "chara/bad_iend_len.png");
        Assert.False(badLengthResult.IsValidPng);
        Assert.Equal(DiagnosticCode.ParseError, badLengthResult.Diagnostic!.Code);

        using var badCrc = new MemoryStream();
        badCrc.Write(SyntheticCardBuilder.PngSignature);
        SyntheticCardBuilder.WriteChunk(badCrc, "IEND", [], [0x00, 0x00, 0x00, 0x00]);
        badCrc.Position = 0;

        var badCrcResult = PngReader.FindPostIendOffset(badCrc, "chara/bad_iend_crc.png");
        Assert.False(badCrcResult.IsValidPng);
        Assert.Equal(DiagnosticCode.ParseError, badCrcResult.Diagnostic!.Code);
    }

    [Fact]
    public void FindPostIendOffset_ExceedingMaxCardFileBytes_ReturnsSizeLimitExceeded()
    {
        var png = SyntheticCardBuilder.BuildMinimalPng();
        var limits = InputLimits.Default with { MaxCardFileBytes = png.Length - 1 };

        using var ms = new MemoryStream(png);
        var result = PngReader.FindPostIendOffset(ms, "chara/oversized.png", limits);

        Assert.False(result.IsValidPng);
        Assert.Equal(DiagnosticCode.SizeLimitExceeded, result.Diagnostic!.Code);
    }
}
