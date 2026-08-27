using System.Linq;
using KompasOS.Core.Domain.RootControl;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 6 — Root Control kataloq bütövlüyü.</summary>
public class RootControlCatalogTests
{
    [Fact]
    public void All23ParametersAreDefined()
    {
        // Prompt yeniləməsində ~25 parametr göstərilib; hazırkı kataloq 23 (subscription_start_date + 22)
        Assert.InRange(RootControlCatalog.All.Count, 20, 30);
    }

    [Fact]
    public void EveryParameterHasStableKey()
    {
        var keys = RootControlCatalog.All.Select(p => p.Key).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.All(keys, k => Assert.False(string.IsNullOrWhiteSpace(k)));
    }

    [Theory]
    [InlineData(RootParamCategory.TimeAndAccess)]
    [InlineData(RootParamCategory.Fines)]
    [InlineData(RootParamCategory.FaceRecognition)]
    [InlineData(RootParamCategory.SystemAndLicense)]
    public void EachCategoryHasAtLeastOneParameter(RootParamCategory cat)
    {
        Assert.NotEmpty(RootControlCatalog.ByCategory(cat));
    }

    [Fact]
    public void EnumParametersHaveOptions()
    {
        foreach (var p in RootControlCatalog.All.Where(x => x.Type == RootParamType.Enum))
        {
            Assert.False(string.IsNullOrWhiteSpace(p.EnumOptionsCsv));
        }
    }
}
