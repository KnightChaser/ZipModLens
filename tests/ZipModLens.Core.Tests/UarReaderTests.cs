using System.Buffers;
using MessagePack;
using ZipModLens.Core.Domain;
using ZipModLens.Core.Readers;
using ZipModLens.Core.Tests.Fixtures;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class UarReaderTests
{
    [Fact]
    public void EndToEndCardPipeline_SyntheticAi002103Oracle_DecodesSevenRecordsAndSixDistinctGuids()
    {
        var oracleRecords = new[]
        {
            SyntheticCardBuilder.EncodeResolveInfo("higeo.FaceMod", 314, 706, 100002686, "ChaFileFace.eyebrowId"),
            SyntheticCardBuilder.EncodeResolveInfo("eyelashesx9ml", 315, 154, 100002567, "ChaFileFace.eyelashesId"),
            SyntheticCardBuilder.EncodeResolveInfo("com.hooh.pogskin", 231, 0, 100001641, "ChaFileBody.skinId", author: "hooh", name: "PogSkin"),
            SyntheticCardBuilder.EncodeResolveInfo("com.hooh.pogskin", 232, 0, 100001638, "ChaFileBody.detailId"),
            SyntheticCardBuilder.EncodeResolveInfo("facepaintml997", 313, 1421, 100002592, "MakeupInfo.PaintID1"),
            SyntheticCardBuilder.EncodeResolveInfo("com.Boy2239.heels8", 247, 109, 100001129, "outfit.ChaFileClothes.ClothesShoes"),
            SyntheticCardBuilder.EncodeResolveInfo("Lesbianon.morepatterns", 348, 1253, 100003503, "outfit.ChaFileClothes.ClothesSocksPattern0")
        };

        var kkex = SyntheticCardBuilder.EncodeKkexWithUar(oracleRecords, unrelatedPluginCount: 11);
        var cardBytes = SyntheticCardBuilder.BuildHs2Card(
            [
                ("Custom", "0.0.0", [1, 2, 3]),
                ("Parameter", "0.0.5", [4, 5]),
                ("Parameter2", "0.0.0", [6, 7]),
                ("KKEx", "3", kkex)
            ]);

        using var ms = new MemoryStream(cardBytes);
        var cardResult = HS2CardReader.ReadStream(ms, "chara/AI_002103_synthetic.png");
        Assert.True(cardResult.IsSuccess);

        var extResult = ExtendedSaveReader.ReadKkex(cardResult.Envelope!.KkexBytes, "chara/AI_002103_synthetic.png");
        Assert.True(extResult.IsSuccess);
        Assert.Equal(UarPresence.Present, extResult.UarPresence);

        var uarResult = UarReader.ReadRecords(extResult.RawInfoRecords, "chara/AI_002103_synthetic.png");
        Assert.True(uarResult.IsComplete);
        Assert.Empty(uarResult.Diagnostics);
        Assert.Equal(7, uarResult.References.Length);

        var distinctGuids = uarResult.References
            .Select(static r => r.NormalizedModId)
            .ToHashSet(ModGuidRules.Comparer);
        Assert.Equal(6, distinctGuids.Count);
        Assert.DoesNotContain("atoz.rozaliya.cherry", distinctGuids);

        // Verify zero-slot records and exact property casing
        Assert.Equal("com.hooh.pogskin", uarResult.References[2].NormalizedModId);
        Assert.Equal(231, uarResult.References[2].CategoryNo);
        Assert.Equal(0, uarResult.References[2].Slot);
        Assert.Equal(100001641, uarResult.References[2].LocalSlot);
        Assert.Equal("ChaFileBody.skinId", uarResult.References[2].Property);
        Assert.Equal(2, uarResult.References[2].SourceOrdinal);

        Assert.Equal("com.hooh.pogskin", uarResult.References[3].NormalizedModId);
        Assert.Equal(232, uarResult.References[3].CategoryNo);
        Assert.Equal(0, uarResult.References[3].Slot);
        Assert.Equal(3, uarResult.References[3].SourceOrdinal);
    }

    [Fact]
    public void ReadRecords_OneMalformedRecordAmongValidRecords_MarksIncompleteWithoutSilentDrop()
    {
        var valid1 = SyntheticCardBuilder.EncodeResolveInfo("mod.one", 240, 1);
        var malformedEmptyGuid = SyntheticCardBuilder.EncodeResolveInfo("   ", 240, 2);
        var valid2 = SyntheticCardBuilder.EncodeResolveInfo("mod.two", 247, 67);

        var result = UarReader.ReadRecords([valid1, malformedEmptyGuid, valid2], "chara/partial.png");

        Assert.False(result.IsComplete);
        Assert.Equal(2, result.References.Length);
        Assert.Equal(0, result.References[0].SourceOrdinal);
        Assert.Equal(2, result.References[1].SourceOrdinal);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.ParseError, diag.Code);
        Assert.Equal(DiagnosticStage.UniversalAutoResolver, diag.Stage);
    }

    [Fact]
    public void ReadRecords_DuplicateCriticalKeyOrTrailingBytes_MarksIncomplete()
    {
        var dupBuffer = new ArrayBufferWriter<byte>();
        var dupWriter = new MessagePackWriter(dupBuffer);
        dupWriter.WriteMapHeader(4);
        dupWriter.Write("ModID");
        dupWriter.Write("mod.a");
        dupWriter.Write("ModID");
        dupWriter.Write("mod.b");
        dupWriter.Write("CategoryNo");
        dupWriter.Write(240);
        dupWriter.Write("Slot");
        dupWriter.Write(1);
        dupWriter.Flush();

        var withTrailing = SyntheticCardBuilder.EncodeResolveInfo("mod.c", 240, 1)
            .Concat(new byte[] { 0x01 })
            .ToArray();

        var result = UarReader.ReadRecords([dupBuffer.WrittenSpan.ToArray(), withTrailing], "chara/bad_records.png");

        Assert.False(result.IsComplete);
        Assert.Empty(result.References);
        Assert.Equal(2, result.Diagnostics.Length);
        Assert.All(result.Diagnostics, static d => Assert.Equal(DiagnosticCode.ParseError, d.Code));
    }
}
