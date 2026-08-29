using System;
using System.Windows;
using System.Windows.Controls;

namespace KompasOS.UI.Controls.LiquidGlass;

/// <summary>
/// Faza 8 — yarı-şəffaf glass panel. FPS &lt; 45 olduqda solid <c>Bg.Card</c>-a keçir
/// (avtomatik fallback). <see cref="ContentControl.Content"/> DP xarici XAML uşaqları
/// göstərir; NameScope pozulmasın deyə <c>ContentControl</c> + <c>ControlTemplate</c> ilə
/// qurulub (Themes/LiquidGlass.xaml-də style). Beləliklə istehlakçı XAML-ində
/// <c>x:Name</c> təyin olunmuş uşaqlar (məsələn PIN pad, PasswordBox) FindName ilə
/// tapıla bilər — code-behind qırılmır.
/// </summary>
public class GlassPanel : ContentControl
{
    static GlassPanel()
    {
        DefaultStyleKeyProperty.OverrideMetadata(
            typeof(GlassPanel),
            new FrameworkPropertyMetadata(typeof(GlassPanel)));
    }

    public static readonly DependencyProperty IsForcedSolidProperty = DependencyProperty.Register(
        nameof(IsForcedSolid), typeof(bool), typeof(GlassPanel), new PropertyMetadata(false));

    private EventHandler<double>? _fpsHandler;

    public GlassPanel()
    {
        Padding = new Thickness(16);
        Focusable = false;
        // Eager subscription — həm real, həm test host-larda fpsChanged callback-ini
        // qeyd edir. Loaded xüsusi olaraq lazım deyil (RaiseEvent testdə etibarsızdır).
        SubscribeToMonitor();
        Loaded += (_, _) => SubscribeToMonitor();
        Unloaded += OnUnloaded;
    }

    public bool IsForcedSolid
    {
        get => (bool)GetValue(IsForcedSolidProperty);
        set => SetValue(IsForcedSolidProperty, value);
    }

    private void SubscribeToMonitor()
    {
        if (_fpsHandler is not null) return;
        var monitor = LiquidGlassRuntime.PerformanceMonitor;
        if (monitor is null) return;

        RefreshForcedSolid(monitor.IsReducedGlassRequested);
        _fpsHandler = (_, _) => RefreshForcedSolid(monitor.IsReducedGlassRequested);
        monitor.FpsChanged += _fpsHandler;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_fpsHandler is null) return;
        var monitor = LiquidGlassRuntime.PerformanceMonitor;
        if (monitor is not null) monitor.FpsChanged -= _fpsHandler;
        _fpsHandler = null;
    }

    private void RefreshForcedSolid(bool reduce)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => IsForcedSolid = reduce));
            return;
        }
        IsForcedSolid = reduce;
    }
}
