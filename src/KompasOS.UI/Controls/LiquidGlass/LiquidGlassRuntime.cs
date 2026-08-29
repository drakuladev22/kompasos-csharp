using KompasOS.UI.Services;

namespace KompasOS.UI.Controls.LiquidGlass;

/// <summary>
/// UserControl-lar DI konteynerinə çıxışa malik deyil (view-lar XAML-dən qurulur) —
/// App.xaml.cs OnStartup zamanı burada singleton PerformanceMonitor-u qeyd edir.
/// Test host-larda null qalır və glass komponentlər blur-lu default rejimdə qalır.
/// </summary>
public static class LiquidGlassRuntime
{
    public static IPerformanceMonitor? PerformanceMonitor { get; set; }
}
