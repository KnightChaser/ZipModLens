using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using MessagePack;
using ZipModLens.Core.Readers;

namespace ZipModLens.Core.Tests.Fixtures;

/// <summary>
/// Independent synthetic PNG and HS2 character card binary builder for Phase 2–3 tests.
/// </summary>
internal static class SyntheticCardBuilder
{
    public static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    public static readonly byte[] IendChunkBytes = [0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82];

    public static byte[] BuildMinimalPng(params (string ChunkType, byte[] Data)[] extraChunks)
    {
        using var ms = new MemoryStream();
        ms.Write(PngSignature);

        // Minimal 13-byte IHDR payload
        WriteChunk(ms, "IHDR", new byte[13]);

        foreach (var (chunkType, data) in extraChunks)
        {
            WriteChunk(ms, chunkType, data);
        }

        ms.Write(IendChunkBytes);
        return ms.ToArray();
    }

    public static void WriteChunk(Stream stream, string chunkType, byte[] data, byte[]? crcOverride = null)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lenBytes, (uint)data.Length);
        stream.Write(lenBytes);

        var typeBytes = Encoding.ASCII.GetBytes(chunkType);
        stream.Write(typeBytes, 0, 4);
        stream.Write(data, 0, data.Length);

        var crc = crcOverride ?? [0x00, 0x00, 0x00, 0x00];
        stream.Write(crc, 0, 4);
    }

    public static byte[] BuildHs2Card(
        (string Name, string Version, byte[] Payload)[] blocks,
        string marker = "【AIS_Chara】",
        string loadVersion = "1.0.0",
        int loadProductNo = 100,
        int language = 0,
        string userId = "user-id-variable-len",
        string dataId = "data-id-variable-len-extra-chars",
        bool reverseDirectoryOrder = false,
        byte[]? trailingBytesAfterPayload = null)
    {
        var descriptors = new List<BlockDescriptor>(blocks.Length);
        using var dataRegion = new MemoryStream();

        foreach (var (name, version, payload) in blocks)
        {
            var pos = dataRegion.Position;
            dataRegion.Write(payload, 0, payload.Length);
            descriptors.Add(new BlockDescriptor(name, version, pos, payload.Length));
        }

        if (reverseDirectoryOrder)
        {
            descriptors.Reverse();
        }

        return BuildHs2CardFromRawDirectory(
            descriptors,
            dataRegion.ToArray(),
            marker,
            loadVersion,
            loadProductNo,
            language,
            userId,
            dataId,
            trailingBytesAfterPayload);
    }

    public static byte[] BuildHs2CardFromRawDirectory(
        IReadOnlyList<BlockDescriptor> descriptors,
        byte[] dataRegion,
        string marker = "【AIS_Chara】",
        string loadVersion = "1.0.0",
        int loadProductNo = 100,
        int language = 0,
        string userId = "user-123",
        string dataId = "data-456",
        byte[]? trailingBytesAfterPayload = null)
    {
        var blockHeaderBytes = EncodeBlockHeader(descriptors);

        using var ms = new MemoryStream();
        var png = BuildMinimalPng();
        ms.Write(png, 0, png.Length);

        using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            bw.Write(loadProductNo);
            bw.Write(marker);
            bw.Write(loadVersion);
            bw.Write(language);
            bw.Write(userId);
            bw.Write(dataId);
            bw.Write(blockHeaderBytes.Length);
            bw.Write(blockHeaderBytes);
            bw.Write((long)dataRegion.Length);
            bw.Write(dataRegion);
            if (trailingBytesAfterPayload is not null)
            {
                bw.Write(trailingBytesAfterPayload);
            }
        }

        return ms.ToArray();
    }

    public static byte[] EncodeBlockHeader(IReadOnlyList<BlockDescriptor> descriptors)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);
        writer.WriteMapHeader(1);
        writer.Write("lstInfo");
        writer.WriteArrayHeader(descriptors.Count);

        foreach (var desc in descriptors)
        {
            writer.WriteMapHeader(4);
            writer.Write("name");
            writer.Write(desc.Name);
            writer.Write("version");
            writer.Write(desc.Version);
            writer.Write("pos");
            writer.Write(desc.Pos);
            writer.Write("size");
            writer.Write(desc.Size);
        }

        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    public static byte[] EncodeKkexWithUar(
        IReadOnlyList<byte[]>? uarInfoRecords,
        string uarKey = ExtendedSaveReader.PrimaryUarPluginId,
        int uarVersion = 0,
        bool includeUarKey = true,
        bool includeInfoKey = true,
        int unrelatedPluginCount = 0)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);

        var totalKeys = unrelatedPluginCount + (includeUarKey ? 1 : 0);
        writer.WriteMapHeader(totalKeys);

        for (var i = 0; i < unrelatedPluginCount; i++)
        {
            writer.Write($"com.unrelated.plugin.{i}");
            writer.WriteArrayHeader(2);
            writer.Write(1);
            writer.WriteMapHeader(1);
            writer.Write("blob");
            writer.Write(new byte[] { 0x01, 0x02, 0x03, (byte)i });
        }

        if (includeUarKey)
        {
            writer.Write(uarKey);
            writer.WriteArrayHeader(2);
            writer.Write(uarVersion);

            if (!includeInfoKey)
            {
                writer.WriteMapHeader(0);
            }
            else if (uarInfoRecords is null)
            {
                writer.WriteMapHeader(1);
                writer.Write("info");
                writer.WriteNil();
            }
            else
            {
                writer.WriteMapHeader(1);
                writer.Write("info");
                writer.WriteArrayHeader(uarInfoRecords.Count);
                foreach (var rec in uarInfoRecords)
                {
                    writer.Write(rec);
                }
            }
        }

        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    public static byte[] EncodeResolveInfo(
        string? modId,
        int categoryNo,
        int slot,
        int? localSlot = null,
        string? property = null,
        string? author = null,
        string? name = null,
        string? website = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        var writer = new MessagePackWriter(buffer);

        var count = 3
            + (localSlot.HasValue ? 1 : 0)
            + (property is not null ? 1 : 0)
            + (author is not null ? 1 : 0)
            + (name is not null ? 1 : 0)
            + (website is not null ? 1 : 0);

        writer.WriteMapHeader(count);

        writer.Write("ModID");
        if (modId is null)
        {
            writer.WriteNil();
        }
        else
        {
            writer.Write(modId);
        }

        writer.Write("CategoryNo");
        writer.Write(categoryNo);

        writer.Write("Slot");
        writer.Write(slot);

        if (localSlot.HasValue)
        {
            writer.Write("LocalSlot");
            writer.Write(localSlot.Value);
        }

        if (property is not null)
        {
            writer.Write("Property");
            writer.Write(property);
        }

        if (author is not null)
        {
            writer.Write("Author");
            writer.Write(author);
        }

        if (name is not null)
        {
            writer.Write("Name");
            writer.Write(name);
        }

        if (website is not null)
        {
            writer.Write("Website");
            writer.Write(website);
        }

        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }
}
