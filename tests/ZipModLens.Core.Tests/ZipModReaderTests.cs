using System.Text;
using ZipModLens.Core.Domain;
using ZipModLens.Core.IO;
using ZipModLens.Core.Readers;
using ZipModLens.Core.Tests.Fixtures;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class ZipModReaderTests
{
    [Fact]
    public void ReadStream_SelectsRootManifestAndCharaCustomCsvsOnly()
    {
        var zipBytes = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>atoz.rozaliya.cherry</guid></manifest>"),
            ("abdata/list/characustom/00/rozaliya_hair.csv", "300\n0\npath\nID,Name\n1,Hair\n"),
            ("abdata/list/characustom/00/rozaliya_top.csv", "240\n0\npath\nID,Name\n1,Top\n"),
            ("abdata/studio/info/item.csv", "ignored studio csv"),
            ("abdata/list/map/map.csv", "ignored map csv"),
            ("abdata/chara/atoz/bundle.unity3d", "ignored bundle"),
            ("sub/manifest.xml", "<manifest schema-ver=\"1\"><guid>nested.ignored</guid></manifest>"));

        using var ms = new MemoryStream(zipBytes);
        var result = ZipModReader.ReadStream(ms, "mods/rozaliya.zipmod");

        Assert.True(result.HasManifest);
        Assert.False(result.HasCsvReadFailure);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(2, result.CharacterCsvEntries.Length);
        Assert.Equal("abdata/list/characustom/00/rozaliya_hair.csv", result.CharacterCsvEntries[0].NormalizedPath);
        Assert.Equal("abdata/list/characustom/00/rozaliya_top.csv", result.CharacterCsvEntries[1].NormalizedPath);
    }

    [Fact]
    public void ReadStream_MissingRootManifest_ReturnsMissingManifestDiagnostic()
    {
        var zipBytes = SyntheticZipmodBuilder.BuildZip(
            ("abdata/list/characustom/00/item.csv", "300\n0\npath\nID\n1\n"));

        using var ms = new MemoryStream(zipBytes);
        var result = ZipModReader.ReadStream(ms, "mods/no_manifest.zipmod");

        Assert.False(result.HasManifest);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.MissingManifest, diag.Code);
    }

    [Fact]
    public void ReadStream_DuplicateRootManifestCaseVariants_ReturnsAmbiguousManifest()
    {
        var zipBytes = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>mod.a</guid></manifest>"),
            ("MANIFEST.XML", "<manifest schema-ver=\"1\"><guid>mod.b</guid></manifest>"));

        using var ms = new MemoryStream(zipBytes);
        var result = ZipModReader.ReadStream(ms, "mods/dup_manifest.zipmod");

        Assert.False(result.HasManifest);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.AmbiguousManifest, diag.Code);
    }

    [Fact]
    public void ReadStream_CorruptZipBytes_ReturnsInvalidArchive()
    {
        using var ms = new MemoryStream(Encoding.ASCII.GetBytes("not a zip archive at all"));
        var result = ZipModReader.ReadStream(ms, "mods/broken.zipmod");

        Assert.False(result.HasManifest);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.InvalidArchive, diag.Code);
    }

    [Fact]
    public void ReadStream_OversizedManifest_ReturnsSizeLimitExceeded()
    {
        var limits = InputLimits.Default with { MaxManifestBytes = 32 };
        var zipBytes = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>" + new string('a', 64) + "</guid></manifest>"));

        using var ms = new MemoryStream(zipBytes);
        var result = ZipModReader.ReadStream(ms, "mods/big_manifest.zipmod", limits);

        Assert.False(result.HasManifest);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.SizeLimitExceeded, diag.Code);
    }

    [Fact]
    public void ReadStream_OversizedCsvEntry_FlagsCsvReadFailureWhilePreservingManifest()
    {
        var limits = InputLimits.Default with { MaxCsvEntryBytes = 32 };
        var zipBytes = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>mod.ok</guid></manifest>"),
            ("abdata/list/characustom/00/big.csv", new string('1', 64)));

        using var ms = new MemoryStream(zipBytes);
        var result = ZipModReader.ReadStream(ms, "mods/big_csv.zipmod", limits);

        Assert.True(result.HasManifest);
        Assert.True(result.HasCsvReadFailure);
        Assert.Empty(result.CharacterCsvEntries);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.SizeLimitExceeded, diag.Code);
        Assert.Equal(DiagnosticStage.CsvList, diag.Stage);
    }

    [Fact]
    public void ReadStream_TooManyZipEntries_ReturnsCollectionLimitExceeded()
    {
        var limits = InputLimits.Default with { MaxZipEntries = 2 };
        var zipBytes = SyntheticZipmodBuilder.BuildZip(
            ("manifest.xml", "<manifest schema-ver=\"1\"><guid>mod.ok</guid></manifest>"),
            ("a.txt", "1"),
            ("b.txt", "2"));

        using var ms = new MemoryStream(zipBytes);
        var result = ZipModReader.ReadStream(ms, "mods/many_entries.zipmod", limits);

        Assert.False(result.HasManifest);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.CollectionLimitExceeded, diag.Code);
    }
}
