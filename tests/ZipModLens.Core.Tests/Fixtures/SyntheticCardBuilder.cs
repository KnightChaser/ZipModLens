using System.Buffers.Binary;
using System.Text;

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
}
