using Xunit;

namespace ZipModLens.Core.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void CoreMetadata_MatchesSpecificationBaseline()
    {
        Assert.Equal("ZipModLens", CoreMetadata.ProductName);
        Assert.Equal("0.1.0", CoreMetadata.SpecificationVersion);
    }

    [Fact]
    public void CoreAssembly_DoesNotReferenceWpfOrMvvmAssemblies()
    {
        var referencedNames = typeof(CoreMetadata).Assembly
            .GetReferencedAssemblies()
            .Select(static a => a.Name)
            .Where(static n => n is not null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.DoesNotContain("PresentationFramework", referencedNames);
        Assert.DoesNotContain("PresentationCore", referencedNames);
        Assert.DoesNotContain("WindowsBase", referencedNames);
        Assert.DoesNotContain("CommunityToolkit.Mvvm", referencedNames);
    }
}
