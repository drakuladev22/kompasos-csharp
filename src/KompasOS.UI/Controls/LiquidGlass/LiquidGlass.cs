using System.Windows;

namespace KompasOS.UI.Controls.LiquidGlass;

/// <summary>
/// Faza 8 — Liquid Glass attached property. FPS &lt; 45 EWMA olduqda
/// <see cref="ForcedSolidProperty"/> true qoyulur; XAML style tərəfindən
/// <see cref="System.Windows.Media.Effects.BlurEffect"/> söndürülüb
/// solid <c>Bg.Card</c> fon tətbiq olunur.
/// </summary>
public static class LiquidGlass
{
    public static readonly DependencyProperty ForcedSolidProperty = DependencyProperty.RegisterAttached(
        "ForcedSolid",
        typeof(bool),
        typeof(LiquidGlass),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static void SetForcedSolid(DependencyObject element, bool value) =>
        element.SetValue(ForcedSolidProperty, value);

    public static bool GetForcedSolid(DependencyObject element) =>
        (bool)element.GetValue(ForcedSolidProperty);
}
