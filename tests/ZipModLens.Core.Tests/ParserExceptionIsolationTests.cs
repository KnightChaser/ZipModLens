using System.Buffers;
using System.Text;
using MessagePack;
using ZipModLens.Core.Domain;
using ZipModLens.Core.Readers;
using ZipModLens.Core.Scanning;
using ZipModLens.Core.Tests.Fixtures;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class ParserExceptionIsolationTests : IDisposable
{
    private readonly string _tempRoot;

    public ParserExceptionIsolationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ZipModLens_FIX03_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "mods"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "UserData", "chara"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void InvalidNumericConversion_ReturnsParseError()
    {
        // 1. ExtendedSaveReader: UAR PluginData version exceeds Int32 range (triggers OverflowException in ReadInt32)
        var kkexBuf = new ArrayBufferWriter<byte>();
        var kkexWriter = new MessagePackWriter(kkexBuf);
        kkexWriter.WriteMapHeader(1);
        kkexWriter.Write(ExtendedSaveReader.PrimaryUarPluginId);
        kkexWriter.WriteArrayHeader(2);
        kkexWriter.Write((long)int.MaxValue + 100L);
        kkexWriter.WriteMapHeader(0);
        kkexWriter.Flush();

        var extResult = ExtendedSaveReader.ReadKkex(kkexBuf.WrittenSpan.ToArray(), "chara/overflow_version.png");
        Assert.False(extResult.IsSuccess);
        Assert.Single(extResult.Diagnostics, static d => d.Code == DiagnosticCode.ParseError);

        // 2. UarReader: Slot exceeds Int32 range (triggers OverflowException in ReadInt32)
        var uarBuf = new ArrayBufferWriter<byte>();
        var uarWriter = new MessagePackWriter(uarBuf);
        uarWriter.WriteMapHeader(3);
        uarWriter.Write("ModID");
        uarWriter.Write("com.overflow.mod");
        uarWriter.Write("CategoryNo");
        uarWriter.Write(240);
        uarWriter.Write("Slot");
        uarWriter.Write((long)int.MaxValue + 42L);
        uarWriter.Flush();

        var uarResult = UarReader.ReadRecords([uarBuf.WrittenSpan.ToArray()], "chara/overflow_slot.png");
        Assert.False(uarResult.IsComplete);
        Assert.Empty(uarResult.References);
        Assert.Single(uarResult.Diagnostics, static d => d.Code == DiagnosticCode.ParseError);

        // 3. HS2CardReader: BlockHeader pos exceeds Int64 range (UInt64.MaxValue triggers OverflowException in ReadInt64)
        var headerBuf = new ArrayBufferWriter<byte>();
        var headerWriter = new MessagePackWriter(headerBuf);
        headerWriter.WriteMapHeader(1);
        headerWriter.Write("lstInfo");
        headerWriter.WriteArrayHeader(1);
        headerWriter.WriteMapHeader(4);
        headerWriter.Write("name");
        headerWriter.Write("KKEx");
        headerWriter.Write("version");
        headerWriter.Write("3");
        headerWriter.Write("pos");
        headerWriter.Write(ulong.MaxValue);
        headerWriter.Write("size");
        headerWriter.Write(0L);
        headerWriter.Flush();

        var cardBytes = BuildCardWithRawBlockHeader(headerBuf.WrittenSpan.ToArray(), []);
        using var ms = new MemoryStream(cardBytes);
        var cardResult = HS2CardReader.ReadStream(ms, "chara/overflow_pos.png");
        Assert.False(cardResult.IsSuccess);
        Assert.Single(cardResult.Diagnostics, static d => d.Code == DiagnosticCode.ParseError);
    }

    [Fact]
    public void UnsupportedVersion_ReturnsUnsupportedFormat()
    {
        var kkex = SyntheticCardBuilder.EncodeKkexWithUar([], uarVersion: 99);
        var extResult = ExtendedSaveReader.ReadKkex(kkex, "chara/unsupported_uar_ver.png");
        Assert.False(extResult.IsSuccess);
        Assert.Single(extResult.Diagnostics, static d => d.Code == DiagnosticCode.UnsupportedFormat);

        var cardBytes = SyntheticCardBuilder.BuildHs2Card([("Parameter2", "0.0.0", [1])], loadVersion: "5.0.0");
        using var ms = new MemoryStream(cardBytes);
        var cardResult = HS2CardReader.ReadStream(ms, "chara/unsupported_card_ver.png");
        Assert.False(cardResult.IsSuccess);
        Assert.Single(cardResult.Diagnostics, static d => d.Code == DiagnosticCode.UnsupportedFormat);
    }

    [Fact]
    public void TruncatedPayload_ReturnsParseError()
    {
        // Truncated KKEx MessagePack map
        var truncatedKkex = new byte[] { 0x81, 0xA5, (byte)'h', (byte)'e' };
        var extResult = ExtendedSaveReader.ReadKkex(truncatedKkex, "chara/trunc_kkex.png");
        Assert.False(extResult.IsSuccess);
        Assert.Single(extResult.Diagnostics, static d => d.Code == DiagnosticCode.ParseError);

        // Truncated UAR ResolveInfo record
        var validRecord = SyntheticCardBuilder.EncodeResolveInfo("com.test.mod", 240, 1);
        var uarResult = UarReader.ReadRecords([validRecord[..^4]], "chara/trunc_uar.png");
        Assert.False(uarResult.IsComplete);
        Assert.Single(uarResult.Diagnostics, static d => d.Code == DiagnosticCode.ParseError);
    }

    [Fact]
    public void InvalidBlockRange_ReturnsParseError()
    {
        var cardBytes = SyntheticCardBuilder.BuildHs2CardFromRawDirectory(
            [new BlockDescriptor("KKEx", "3", -5, 10)],
            dataRegion: new byte[20]);

        using var ms = new MemoryStream(cardBytes);
        var result = HS2CardReader.ReadStream(ms, "chara/negative_block.png");
        Assert.False(result.IsSuccess);
        Assert.Single(result.Diagnostics, static d => d.Code == DiagnosticCode.InvalidBlockInterval);
    }

    [Fact]
    public void FailedCard_DoesNotBecomeDependencyFreeCard()
    {
        // Card with overflowing UAR plugin version must fail, never become Succeeded + NoUarData
        var kkexBuf = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(kkexBuf);
        writer.WriteMapHeader(1);
        writer.Write(ExtendedSaveReader.PrimaryUarPluginId);
        writer.WriteArrayHeader(2);
        writer.Write((long)int.MaxValue + 1L);
        writer.WriteMapHeader(0);
        writer.Flush();

        var cardBytes = SyntheticCardBuilder.BuildHs2Card([("Parameter2", "0.0.0", [1]), ("KKEx", "3", kkexBuf.WrittenSpan.ToArray())]);
        using var ms = new MemoryStream(cardBytes);
        var result = CardScanner.ScanStream(ms, "chara/broken_uar.png", "chara/broken_uar.png");

        Assert.Equal(FileResultStatus.Failed, result.Status);
        Assert.Null(result.Value);
        Assert.Contains(result.Diagnostics, static d => d.Code == DiagnosticCode.ParseError);
    }

    [Fact]
    public void Cancellation_IsNotConvertedIntoParseFailure()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var validCard = SyntheticCardBuilder.BuildHs2Card([("Parameter2", "0.0.0", [1])]);
        using var cardMs = new MemoryStream(validCard);
        Assert.ThrowsAny<OperationCanceledException>(() => HS2CardReader.ReadStream(cardMs, "chara/c.png", cancellationToken: cts.Token));

        var validKkex = SyntheticCardBuilder.EncodeKkexWithUar([]);
        Assert.ThrowsAny<OperationCanceledException>(() => ExtendedSaveReader.ReadKkex(validKkex, "chara/c.png", cancellationToken: cts.Token));

        var validRecord = SyntheticCardBuilder.EncodeResolveInfo("com.test.mod", 240, 1);
        Assert.ThrowsAny<OperationCanceledException>(() => UarReader.ReadRecords([validRecord], "chara/c.png", cancellationToken: cts.Token));

        var validZip = SyntheticZipmodBuilder.BuildZip(("manifest.xml", "<manifest schema-ver=\"1\"><guid>a</guid></manifest>"));
        using var zipMs = new MemoryStream(validZip);
        Assert.ThrowsAny<OperationCanceledException>(() => ZipModReader.ReadStream(zipMs, "mods/m.zipmod", cancellationToken: cts.Token));
    }

    [Fact]
    public void MalformedCard_DoesNotAbortDirectoryScan()
    {
        var charaDir = Path.Combine(_tempRoot, "UserData", "chara");
        var validCard = SyntheticCardBuilder.BuildHs2Card(
            [
                ("Parameter2", "0.0.0", [1]),
                ("KKEx", "3", SyntheticCardBuilder.EncodeKkexWithUar([SyntheticCardBuilder.EncodeResolveInfo("com.ok.mod", 240, 1)]))
            ]);

        for (var i = 0; i < 100; i++)
        {
            File.WriteAllBytes(Path.Combine(charaDir, $"valid_{i:D3}.png"), validCard);
        }

        // Write 1 card that triggers OverflowException in ExtendedSaveReader.ReadInt32()
        var overflowKkex = new ArrayBufferWriter<byte>();
        var w = new MessagePackWriter(overflowKkex);
        w.WriteMapHeader(1);
        w.Write(ExtendedSaveReader.PrimaryUarPluginId);
        w.WriteArrayHeader(2);
        w.Write((long)int.MaxValue + 500L);
        w.WriteMapHeader(0);
        w.Flush();

        var badCard = SyntheticCardBuilder.BuildHs2Card([("Parameter2", "0.0.0", [1]), ("KKEx", "3", overflowKkex.WrittenSpan.ToArray())]);
        File.WriteAllBytes(Path.Combine(charaDir, "overflow_bad.png"), badCard);

        var scan = CardScanner.ScanDirectory(charaDir);

        Assert.Equal(101, scan.Counts.Attempted);
        Assert.Equal(100, scan.Counts.Succeeded);
        Assert.Equal(1, scan.Counts.Failed);
        var failed = Assert.Single(scan.Files, static f => f.Status == FileResultStatus.Failed);
        Assert.Equal("overflow_bad.png", failed.RelativePath);
        Assert.Contains(failed.Diagnostics, static d => d.Code == DiagnosticCode.ParseError);
    }

    [Fact]
    public void MalformedArchive_DoesNotAbortInventoryScan()
    {
        var modsDir = Path.Combine(_tempRoot, "mods");
        for (var i = 0; i < 100; i++)
        {
            var zip = SyntheticZipmodBuilder.BuildZip(
                ("manifest.xml", $"<manifest schema-ver=\"1\"><guid>com.ok.mod{i:D3}</guid></manifest>"));
            File.WriteAllBytes(Path.Combine(modsDir, $"valid_{i:D3}.zipmod"), zip);
        }

        File.WriteAllBytes(Path.Combine(modsDir, "corrupt_one.zipmod"), [0x50, 0x4B, 0x03, 0x04, 0xFF, 0xFF]);

        var inv = ModScanner.ScanDirectory(modsDir);

        Assert.Equal(101, inv.Counts.Attempted);
        Assert.Equal(100, inv.Counts.Succeeded);
        Assert.Equal(1, inv.Counts.Failed);
        Assert.False(inv.IsProviderDiscoveryComplete);
    }

    [Fact]
    public async Task MixedValidAndInvalidFiles_PreservesValidResults()
    {
        var modsDir = Path.Combine(_tempRoot, "mods");
        var charaDir = Path.Combine(_tempRoot, "UserData", "chara");

        var modZip = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>com.ok.mod</guid></manifest>"),
            ("abdata/list/characustom/00/items.csv", "240\n0\npath\nID,Name\n1,Item1\n"));
        File.WriteAllBytes(Path.Combine(modsDir, "ok.zipmod"), modZip);

        var validCard = SyntheticCardBuilder.BuildHs2Card(
            [
                ("Parameter2", "0.0.0", [1]),
                ("KKEx", "3", SyntheticCardBuilder.EncodeKkexWithUar([SyntheticCardBuilder.EncodeResolveInfo("com.ok.mod", 240, 1)]))
            ]);
        for (var i = 0; i < 100; i++)
        {
            File.WriteAllBytes(Path.Combine(charaDir, $"ok_{i:D3}.png"), validCard);
        }

        // 1 invalid card with overflowing UAR Slot
        var overflowRecord = new ArrayBufferWriter<byte>();
        var rw = new MessagePackWriter(overflowRecord);
        rw.WriteMapHeader(3);
        rw.Write("ModID");
        rw.Write("com.ok.mod");
        rw.Write("CategoryNo");
        rw.Write(240);
        rw.Write("Slot");
        rw.Write((long)int.MaxValue + 7L);
        rw.Flush();

        var badCard = SyntheticCardBuilder.BuildHs2Card(
            [
                ("Parameter2", "0.0.0", [1]),
                ("KKEx", "3", SyntheticCardBuilder.EncodeKkexWithUar([overflowRecord.WrittenSpan.ToArray()]))
            ]);
        File.WriteAllBytes(Path.Combine(charaDir, "bad_overflow.png"), badCard);

        var snapshot = await ScanCoordinator.RunAsync(ScanCoordinator.CreateScopeFromGameRoot(_tempRoot));

        Assert.Equal(ScanCompletionState.Partial, snapshot.CompletionState);
        Assert.Equal(101, snapshot.CardFileCounts.Attempted);
        Assert.Equal(100, snapshot.CardFileCounts.Succeeded);
        Assert.Equal(1, snapshot.CardFileCounts.Failed);
        Assert.Equal(100, snapshot.Decisions.Length);
        Assert.All(snapshot.Decisions, static d => Assert.Equal(ReferenceOutcome.Resolved, d.Outcome));
    }

    private static byte[] BuildCardWithRawBlockHeader(byte[] rawBlockHeader, byte[] dataRegion)
    {
        using var ms = new MemoryStream();
        var png = SyntheticCardBuilder.BuildMinimalPng();
        ms.Write(png, 0, png.Length);

        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        bw.Write(100);
        bw.Write("【AIS_Chara】");
        bw.Write("1.0.0");
        bw.Write(0);
        bw.Write("user");
        bw.Write("data");
        bw.Write(rawBlockHeader.Length);
        bw.Write(rawBlockHeader);
        bw.Write((long)dataRegion.Length);
        bw.Write(dataRegion);
        return ms.ToArray();
    }
}
