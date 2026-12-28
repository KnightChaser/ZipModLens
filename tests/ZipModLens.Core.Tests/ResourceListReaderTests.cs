using System.Text;
using ZipModLens.Core.Domain;
using ZipModLens.Core.Readers;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class ResourceListReaderTests
{
    [Fact]
    public void ReadAll_RozaliyaOracleLists_IndexesThreeObservedKeysWithCompleteCoverage()
    {
        var entries = new[]
        {
            MakeEntry("abdata/list/characustom/00/rozaliya_hair.csv", "300\n0\nchara/hair\nID,Name,MainAB\n1,Rozaliya Hair,ab.unity3d\n"),
            MakeEntry("abdata/list/characustom/00/rozaliya_shoes.csv", "247\n0\nchara/shoes\nID,Name,MainAB\n67,Rozaliya Shoes,ab.unity3d\n"),
            MakeEntry("abdata/list/characustom/00/rozaliya_top.csv", "240\n0\nchara/top\nID,Name,MainAB\n1,Rozaliya Top,ab.unity3d\n")
        };

        var result = ResourceListReader.ReadAll(entries, hasUpstreamCsvReadFailure: false, "mods/rozaliya.zipmod");

        Assert.Empty(result.Diagnostics);
        Assert.Equal(CategoryCoverageState.Complete, result.Coverage.OverallState);
        Assert.Equal(3, result.ResourceKeys.Count);
        Assert.Contains(new ResourceKey(300, 1), result.ResourceKeys);
        Assert.Contains(new ResourceKey(247, 67), result.ResourceKeys);
        Assert.Contains(new ResourceKey(240, 1), result.ResourceKeys);
    }

    [Fact]
    public void ReadAll_ZeroSlotAcrossMultipleCategoriesAndUtf8Bom_IndexesBothDistinctKeys()
    {
        var bom = Encoding.UTF8.GetPreamble();
        var skinBytes = bom.Concat(Encoding.UTF8.GetBytes("231\r\n0\r\npath\r\nID,Name\r\n0,Skin\r\n\r\n")).ToArray();
        var detailBytes = Encoding.UTF8.GetBytes("232\n0\npath\nID,Name\n0,Detail\n");

        var result = ResourceListReader.ReadAll(
            [
                new ZipCsvEntry("abdata/list/characustom/00/skin.csv", skinBytes),
                new ZipCsvEntry("abdata/list/characustom/00/detail.csv", detailBytes)
            ],
            hasUpstreamCsvReadFailure: false,
            "mods/pogskin.zipmod");

        Assert.Empty(result.Diagnostics);
        Assert.True(result.Coverage.IsCategoryComplete(231));
        Assert.True(result.Coverage.IsCategoryComplete(232));
        Assert.Contains(new ResourceKey(231, 0), result.ResourceKeys);
        Assert.Contains(new ResourceKey(232, 0), result.ResourceKeys);
    }

    [Fact]
    public void ReadAll_QuotedFieldWithEmbeddedComma_EmitsCompatibilityWarningAndParsesId()
    {
        var entries = new[]
        {
            MakeEntry("abdata/list/characustom/00/quoted.csv", "240\n0\npath\nID,Name,MainAB\n10,\"Top, Red\",ab.unity3d\n")
        };

        var result = ResourceListReader.ReadAll(entries, hasUpstreamCsvReadFailure: false, "mods/quoted.zipmod");

        Assert.Contains(new ResourceKey(240, 10), result.ResourceKeys);
        Assert.Equal(CategoryCoverageState.Complete, result.Coverage.OverallState);
        var warn = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCode.QuotedCsvFieldWarning, warn.Code);
        Assert.Equal(DiagnosticSeverity.Warning, warn.Severity);
    }

    [Fact]
    public void ReadAll_MissingIdHeaderOrMalformedRow_MarksCategoryAndOverallIncomplete()
    {
        var entries = new[]
        {
            MakeEntry("abdata/list/characustom/00/no_id.csv", "240\n0\npath\nName,MainAB\nTop,ab.unity3d\n"),
            MakeEntry("abdata/list/characustom/00/bad_row.csv", "247\n0\npath\nID,Name\n1,Ok\nabc,Broken\n")
        };

        var result = ResourceListReader.ReadAll(entries, hasUpstreamCsvReadFailure: false, "mods/bad.zipmod");

        Assert.Equal(CategoryCoverageState.Incomplete, result.Coverage.OverallState);
        Assert.False(result.Coverage.IsCategoryComplete(240));
        Assert.False(result.Coverage.IsCategoryComplete(247));
        Assert.Contains(new ResourceKey(247, 1), result.ResourceKeys);
        Assert.Contains(result.Diagnostics, static d => d.Code == DiagnosticCode.UnexpectedCsvLayout);
        Assert.Contains(result.Diagnostics, static d => d.Code == DiagnosticCode.MalformedCsvRow);
    }

    [Fact]
    public void ReadAll_UpstreamCsvReadFailure_MarksOverallCoverageIncomplete()
    {
        var result = ResourceListReader.ReadAll([], hasUpstreamCsvReadFailure: true, "mods/failed_csv.zipmod");

        Assert.Equal(CategoryCoverageState.Incomplete, result.Coverage.OverallState);
        Assert.False(result.Coverage.IsCategoryComplete(300));
    }

    private static ZipCsvEntry MakeEntry(string path, string content) =>
        new(path, Encoding.UTF8.GetBytes(content));
}
