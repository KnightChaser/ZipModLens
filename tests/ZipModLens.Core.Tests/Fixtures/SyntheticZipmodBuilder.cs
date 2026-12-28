using System.IO.Compression;
using System.Text;

namespace ZipModLens.Core.Tests.Fixtures;

/// <summary>
/// Independent synthetic ZIP builder for archive, manifest, and CSV parser tests.
/// </summary>
internal static class SyntheticZipmodBuilder
{
    public static byte[] BuildZip(params (string EntryPath, byte[] Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (entryPath, content) in entries)
            {
                var entry = archive.CreateEntry(entryPath, CompressionLevel.Optimal);
                using var entryStream = entry.Open();
                entryStream.Write(content, 0, content.Length);
            }
        }

        return ms.ToArray();
    }

    public static byte[] BuildZip(params (string EntryPath, string Utf8Text)[] entries) =>
        BuildZip(entries.Select(static e => (e.EntryPath, Encoding.UTF8.GetBytes(e.Utf8Text))).ToArray());
}
