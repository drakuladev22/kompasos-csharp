using System.Linq;
using KompasOS.Core.Domain.RootControl;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 6 — Root Control kataloq bütövlüyü.</summary>
public class RootControlCatalogTests
{
    /// <summary>
    /// Kataloqun ölçüsü artıq SABİT DEYİL — o, «kodun oxuduğu parametrlər» çoxluğuna
    /// bərabərdir və həmin bərabərlik <c>RootCatalogMatchesWiredLimitsTests</c>-də
    /// hər iki istiqamətdə yoxlanılır.
    ///
    /// <para>
    /// <b>Nə dəyişdi:</b> əvvəl bu test «kataloq 20–30 parametr olmalıdır» deyirdi, çünki
    /// dizayn niyyəti «~23 Root parametri» idi. Praktikada isə kod 84 parametr oxuyurdu və
    /// onların 78-i paneldə YOX idi — yəni sabit say testi məhz həmin boşluğu QORUYURDU.
    /// İndi yeganə meyar budur: kataloq boş deyil, qalanını qapı testi zorlayır.
    /// </para>
    /// </summary>
    [Fact]
    public void Catalog_is_not_empty()
    {
        Assert.NotEmpty(RootControlCatalog.All);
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
