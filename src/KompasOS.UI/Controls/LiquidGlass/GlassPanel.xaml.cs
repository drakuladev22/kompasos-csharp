using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace KompasOS.UI.Controls.LiquidGlass;

/// <summary>
/// Faza 8 — yarı-şəffaf glass panel. FPS &lt; 45 olduqda solid <c>Bg.Card</c>-a keçir
/// (avtomatik fallback). <see cref="Body"/> DP xarici XAML uşaqları burada göstərir —
/// mətn glass blur-un ÜSTÜNDƏ ContentPresenter-lə render olur, ona görə soft görünmür.
/// </summary>
[ContentProperty(nameof(Body))]
public partial class GlassPanel : UserControl
{
    public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(
        nameof(Body), typeof(object), typeof(GlassPanel), new PropertyMetadata(null));

    public static readonly DependencyProperty BodyPaddingProperty = DependencyProperty.Register(
        nameof(BodyPadding), typeof(Thickness), typeof(GlassPanel), new PropertyMetadata(new Thickness(16)));

    public static readonly DependencyProperty IsForcedSolidProperty = DependencyProperty.Register(
        nameof(IsForcedSolid), typeof(bool), typeof(GlassPanel), new PropertyMetadata(false));

    private EventHandler<double>? _fpsHandler;

    public GlassPanel()
    {
        InitializeComponent();
        // Eager subscription — ctor həm real, həm test host-larda fpsChanged callback-ini
        // qeyd edir. Loaded xüsusi olaraq lazım deyil (RaiseEvent testdə etibarsızdır).
        SubscribeToMonitor();
        Loaded += (_, _) => SubscribeToMonitor();
        Unloaded += OnUnloaded;
    }

    public object? Body
    {
        get => GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    public Thickness BodyPadding
    {
        get => (Thickness)GetValue(BodyPaddingProperty);
        set => SetValue(BodyPaddingProperty, value);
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
        // FpsChanged UI-thread-dən fire olsa da, təhlükəsizlik üçün Dispatcher.CheckAccess.
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => IsForcedSolid = reduce));
            return;
        }
        IsForcedSolid = reduce;
    }
}
