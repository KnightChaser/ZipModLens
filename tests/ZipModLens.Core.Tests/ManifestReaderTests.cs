using System.Text;
using ZipModLens.Core.Domain;
using ZipModLens.Core.Readers;
using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class ManifestReaderTests
{
    [Fact]
    public void Read_ValidUniversalManifestWithUnknownExtensions_PreservesMetadata()
    {
        const string xml = """
            <manifest schema-ver="1">
              <guid>  atoz.rozaliya.cherry  </guid>
              <name>rozaliya</name>
              <version>2.1</version>
              <author>atoz</author>
              <AI_HeelsData>
                <heel id="67" />
              </AI_HeelsData>
            </manifest>
            """;

        var result = ManifestReader.Read(Encoding.UTF8.GetBytes(xml), "mods/rozaliya.zipmod");

        Assert.True(result.IsSuccess);
        Assert.Equal(GameCompatibilityStatus.Universal, result.Compatibility);
        Assert.Empty(result.Diagnostics);

        var manifest = result.Manifest!;
        Assert.Equal(1, manifest.SchemaVersion);
        Assert.Equal("  atoz.rozaliya.cherry  ", manifest.RawGuid);
        Assert.Equal("atoz.rozaliya.cherry", manifest.NormalizedGuid);
        Assert.Equal("rozaliya", manifest.Name);
        Assert.Equal("2.1", manifest.Version);
        Assert.Equal("atoz", manifest.Author);
        Assert.Empty(manifest.DeclaredGames);
    }

    [Fact]
    public void Read_Hs2AliasGameTag_MarksCompatibleHs2()
    {
        const string xml = """
            <manifest schema-ver="1">
              <guid>com.example.hs2mod</guid>
              <game>AI Girl</game>
              <game>Honey Select 2</game>
            </manifest>
            """;

        var result = ManifestReader.Read(Encoding.UTF8.GetBytes(xml), "mods/hs2.zipmod");

        Assert.True(result.IsSuccess);
        Assert.Equal(GameCompatibilityStatus.CompatibleHs2, result.Compatibility);
        Assert.Equal<string>(["AI Girl", "Honey Select 2"], result.Manifest!.DeclaredGames);
    }

    [Fact]
    public void Read_IncompatibleGameTag_PreservesManifestAndEmitsIncompatibleDiagnostic()
    {
        const string xml = """
            <manifest schema-ver="1">
              <guid>com.example.kkmod</guid>
              <game>Koikatsu</game>
            </manifest>
            """;

        var result = ManifestReader.Read(Encoding.UTF8.GetBytes(xml), "mods/kk.zipmod");

        Assert.True(result.IsSuccess);
        Assert.Equal(GameCompatibilityStatus.IncompatibleGame, result.Compatibility);
        Assert.Contains(result.Diagnostics, static d => d.Code == DiagnosticCode.IncompatibleGame);
    }

    [Fact]
    public void Read_MigrationHints_ParsesMigrateMigrateAllStripAllAndFlagsSymbolicCategory()
    {
        const string xml = """
            <manifest schema-ver="1">
              <guid>com.example.new</guid>
              <migrationInfo>
                <info guidOld="com.old.numeric" category="247" idOld="109" idNew="200" />
                <info migrationType="Migrate" guidOld="com.old.symbolic" category="fo_shoes" idOld="10" idNew="11" />
                <info migrationType="MigrateAll" guidOld="com.old.all" />
                <info migrationType="StripAll" guidOld="com.old.strip" />
              </migrationInfo>
            </manifest>
            """;

        var result = ManifestReader.Read(Encoding.UTF8.GetBytes(xml), "mods/migrated.zipmod");

        Assert.True(result.IsSuccess);
        var hints = result.Manifest!.MigrationHints;
        Assert.Equal(4, hints.Length);

        Assert.Equal(MigrationType.Migrate, hints[0].Type);
        Assert.Equal("com.example.new", hints[0].GuidNew);
        Assert.Equal(247, hints[0].ResolvedCategoryNo);
        Assert.False(hints[0].HasUnresolvedCategory);

        Assert.Equal(MigrationType.Migrate, hints[1].Type);
        Assert.Equal("fo_shoes", hints[1].RawCategory);
        Assert.Null(hints[1].ResolvedCategoryNo);
        Assert.True(hints[1].HasUnresolvedCategory);

        Assert.Equal(MigrationType.MigrateAll, hints[2].Type);
        Assert.Equal("com.example.new", hints[2].GuidNew);

        Assert.Equal(MigrationType.StripAll, hints[3].Type);
        Assert.Null(hints[3].GuidNew);

        Assert.Contains(result.Diagnostics, static d => d.Code == DiagnosticCode.UnresolvedMigrationCategory);
    }

    [Theory]
    [InlineData("<manifest schema-ver=\"2\"><guid>x</guid></manifest>", DiagnosticCode.UnsupportedFormat)]
    [InlineData("<manifest><guid>x</guid></manifest>", DiagnosticCode.UnsupportedFormat)]
    [InlineData("<manifest schema-ver=\"1\"><guid>   </guid></manifest>", DiagnosticCode.MissingGuid)]
    [InlineData("<manifest schema-ver=\"1\"><name>no guid</name></manifest>", DiagnosticCode.MissingGuid)]
    [InlineData("<!DOCTYPE x [<!ENTITY e \"1\">]><manifest schema-ver=\"1\"><guid>x</guid></manifest>", DiagnosticCode.ProhibitedXmlDtd)]
    public void Read_InvalidManifests_ReturnExpectedDiagnosticCode(string xml, DiagnosticCode expectedCode)
    {
        var result = ManifestReader.Read(Encoding.UTF8.GetBytes(xml), "mods/bad.zipmod");

        Assert.False(result.IsSuccess);
        var diag = Assert.Single(result.Diagnostics);
        Assert.Equal(expectedCode, diag.Code);
    }
}
