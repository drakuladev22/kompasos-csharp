using KompasOS.UI.Controls.HaulixShell;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Faza 8 — Haulix Shell komponent testləri: StatusBadge/TrendBadge/CountBadge davranışı
/// + AppSidebar collapsed/expanded en. WPF UserControl-lər STA tələb edir, ona görə
/// hər test <see cref="Sta.Run"/> altında.
/// </summary>
public class HaulixShellTests
{
    [Theory]
    [InlineData(StatusKind.Aktiv, "Aktiv")]
    [InlineData(StatusKind.Diqqət, "Diqqət")]
    [InlineData(StatusKind.Problem, "Problem")]
    [InlineData(StatusKind.Gözləmə, "Gözləmə")]
    [InlineData(StatusKind.Məlumat, "Məlumat")]
    public void StatusBadge_MapsKindToColorAndLabel(StatusKind kind, string expectedLabel) => Sta.Run(() =>
    {
        var badge = new StatusBadge { Kind = kind };
        Assert.Equal(expectedLabel, badge.EffectiveLabel);
        // Explicit label override qəbul olunur.
        badge.Label = "Xüsusi";
        Assert.Equal("Xüsusi", badge.EffectiveLabel);
        // Label boş qayıdanda enum ad-ı yenidən oturur.
        badge.Label = string.Empty;
        Assert.Equal(expectedLabel, badge.EffectiveLabel);
    });

    [Fact]
    public void TrendBadge_NegativePercent_FlipsToDown() => Sta.Run(() =>
    {
        var b = new TrendBadge { Direction = TrendKind.Up, Percent = -3.7 };
        Assert.Equal(TrendKind.Down, b.EffectiveDirection);
    });

    [Fact]
    public void TrendBadge_ZeroPercent_ShowsFlat() => Sta.Run(() =>
    {
        var b = new TrendBadge { Direction = TrendKind.Up, Percent = 0.0 };
        Assert.Equal(TrendKind.Flat, b.EffectiveDirection);
    });

    [Fact]
    public void CountBadge_ZeroCount_IsCollapsed() => Sta.Run(() =>
    {
        var b = new CountBadge { Count = 0 };
        Assert.Equal(System.Windows.Visibility.Collapsed, b.Visibility);
    });

    [Fact]
    public void CountBadge_OverMax_Shows99Plus() => Sta.Run(() =>
    {
        var b = new CountBadge { Count = 150 };
        Assert.Equal("99+", b.EffectiveText);
        Assert.Equal(System.Windows.Visibility.Visible, b.Visibility);
    });

    [Fact]
    public void AppSidebar_Collapsed_Width64_Expanded_Width240() => Sta.Run(() =>
    {
        var s = new AppSidebar();
        Assert.True(s.IsExpanded);
        Assert.Equal(AppSidebar.ExpandedWidth, s.EffectiveWidth);
        Assert.Equal(240.0, s.EffectiveWidth);

        s.IsExpanded = false;
        Assert.Equal(AppSidebar.CollapsedWidth, s.EffectiveWidth);
        Assert.Equal(64.0, s.EffectiveWidth);
    });
}
