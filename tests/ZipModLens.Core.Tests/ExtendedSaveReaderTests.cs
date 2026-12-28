using System.Buffers;
using MessagePack;
using ZipModLens.Core.Domain;
using ZipModLens.Core.IO;
using ZipModLens.Core.Readers;
using ZipModLens.Core.Tests.Fixtures;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class ExtendedSaveReaderTests
{
    [Fact]
    public void ReadKkex_SkipsElevenUnrelatedPluginsAndIsolatesUarRecords()
    {
        var rawRec1 = new byte[] { 0x80 };
        var rawRec2 = new byte[] { 0x81, 0xA1, (byte)'a', 0x01 };
        var kkex = SyntheticCardBuilder.EncodeKkexWithUar(
            [rawRec1, rawRec2],
            unrelatedPluginCount: 11);

        var result = ExtendedSaveReader.ReadKkex(kkex, "chara/card.png");

        Assert.True(result.IsSuccess);
        Assert.Equal(UarPresence.Present, result.UarPresence);
        Assert.Equal(ExtendedSaveReader.PrimaryUarPluginId, result.MatchedPluginId);
        Assert.Equal(0, result.PluginVersion);
        Assert.Equal(2, result.RawInfoRecords.Length);
        Assert.Equal(rawRec1, result.RawInfoRecords[0]);
        Assert.Equal(rawRec2, result.RawInfoRecords[1]);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void ReadKkex_LegacyUarKey_SucceedsAndEmitsInfoDiagnostic()
    {
        var kkex = SyntheticCardBuilder.EncodeKkexWithUar(
            [[0x80]],
            uarKey: ExtendedSaveReader.LegacyUarPluginId);

        var result = ExtendedSaveReader.ReadKkex(kkex, "chara/legacy.png");

        Assert.True(result.IsSuccess);
        Assert.Equal(UarPresence.Present, result.UarPresence);
        Assert.Equal(ExtendedSaveReader.LegacyUarPluginId, result.MatchedPluginId);
        Assert.Single(result.RawInfoRecords);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.LegacyUarKeyUsed, diag.Code);
        Assert.Equal(DiagnosticSeverity.Info, diag.Severity);
    }

    [Fact]
    public void ReadKkex_AbsentKkexOrAbsentUarOrMissingInfoKey_ReportsNoUarData()
    {
        var noKkex = ExtendedSaveReader.ReadKkex(null, "chara/none.png");
        Assert.True(noKkex.IsSuccess);
        Assert.Equal(UarPresence.NoUarData, noKkex.UarPresence);

        var noUar = ExtendedSaveReader.ReadKkex(
            SyntheticCardBuilder.EncodeKkexWithUar(null, includeUarKey: false, unrelatedPluginCount: 3),
            "chara/no_uar.png");
        Assert.True(noUar.IsSuccess);
        Assert.Equal(UarPresence.NoUarData, noUar.UarPresence);

        var noInfo = ExtendedSaveReader.ReadKkex(
            SyntheticCardBuilder.EncodeKkexWithUar(null, includeUarKey: true, includeInfoKey: false),
            "chara/no_info.png");
        Assert.True(noInfo.IsSuccess);
        Assert.Equal(UarPresence.NoUarData, noInfo.UarPresence);
    }

    [Fact]
    public void ReadKkex_EmptyInfoArray_ReportsEmptyInfoArrayDistinctFromNoUarData()
    {
        var kkex = SyntheticCardBuilder.EncodeKkexWithUar([]);

        var result = ExtendedSaveReader.ReadKkex(kkex, "chara/empty_info.png");

        Assert.True(result.IsSuccess);
        Assert.Equal(UarPresence.EmptyInfoArray, result.UarPresence);
        Assert.Empty(result.RawInfoRecords);
    }

    [Fact]
    public void ReadKkex_DeeplyNestedUnrelatedPluginValue_EnforcesDepthLimit()
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);
        writer.WriteMapHeader(1);
        writer.Write("com.malicious.nested");
        for (var i = 0; i < 6; i++)
        {
            writer.WriteArrayHeader(1);
        }

        writer.WriteInt32(0);
        writer.Flush();

        var limits = InputLimits.Default with { MaxMessagePackDepth = 5 };
        var result = ExtendedSaveReader.ReadKkex(buffer.WrittenSpan.ToArray(), "chara/deep.png", limits);

        Assert.False(result.IsSuccess);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.DepthLimitExceeded, diag.Code);
    }

    [Fact]
    public void ReadKkex_BothPrimaryAndLegacyUarKeysNonNull_ReturnsAmbiguousUarPluginData()
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);
        writer.WriteMapHeader(2);
        writer.Write(ExtendedSaveReader.PrimaryUarPluginId);
        writer.WriteArrayHeader(2);
        writer.Write(0);
        writer.WriteMapHeader(0);
        writer.Write(ExtendedSaveReader.LegacyUarPluginId);
        writer.WriteArrayHeader(2);
        writer.Write(0);
        writer.WriteMapHeader(0);
        writer.Flush();

        var result = ExtendedSaveReader.ReadKkex(buffer.WrittenSpan.ToArray(), "chara/both_uar.png");

        Assert.False(result.IsSuccess);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.AmbiguousUarPluginData, diag.Code);
    }
}
