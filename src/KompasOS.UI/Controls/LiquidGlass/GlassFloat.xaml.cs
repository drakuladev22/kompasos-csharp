using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media.Animation;

namespace KompasOS.UI.Controls.LiquidGlass;

public enum GlassFloatAnchor { BottomRight, BottomLeft, TopRight, TopLeft }

/// <summary>
/// Faza 8 — kiçik üzən glass widget (kiosk chat, sürətli əməliyyatlar).
/// Yığcamda 56×56 ikon-düymə, genişlənmişdə 320×400 content sahəsi.
/// <see cref="Anchor"/> DP: parent Canvas-da olsa Canvas.Left/Top, əks halda
/// HorizontalAlignment/VerticalAlignment.
/// </summary>
[ContentProperty(nameof(Body))]
public partial class GlassFloat : UserControl
{
    public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(
        nameof(Body), typeof(object), typeof(GlassFloat), new PropertyMetadata(null));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(GlassFloat), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty CollapsedGlyphProperty = DependencyProperty.Register(
        nameof(CollapsedGlyph), typeof(string), typeof(GlassFloat), new PropertyMetadata("💬"));

    public static readonly DependencyProperty CollapsedTooltipProperty = DependencyProperty.Register(
        nameof(CollapsedTooltip), typeof(string), typeof(GlassFloat), new PropertyMetadata("Aç"));

    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
        nameof(IsExpanded), typeof(bool), typeof(GlassFloat),
        new PropertyMetadata(false, OnIsExpandedChanged));

    public static readonly DependencyProperty AnchorProperty = DependencyProperty.Register(
        nameof(Anchor), typeof(GlassFloatAnchor), typeof(GlassFloat),
        new PropertyMetadata(GlassFloatAnchor.BottomRight, OnAnchorChanged));

    public static readonly DependencyProperty CollapsedVisibilityProperty = DependencyProperty.Register(
        nameof(CollapsedVisibility), typeof(Visibility), typeof(GlassFloat),
        new PropertyMetadata(Visibility.Visible));

    public static readonly DependencyProperty ExpandedVisibilityProperty = DependencyProperty.Register(
        nameof(ExpandedVisibility), typeof(Visibility), typeof(GlassFloat),
        new PropertyMetadata(Visibility.Collapsed));

    public static readonly DependencyProperty IsForcedSolidProperty = DependencyProperty.Register(
        nameof(IsForcedSolid), typeof(bool), typeof(GlassFloat), new PropertyMetadata(false));

    private EventHandler<double>? _fpsHandler;

    public GlassFloat()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ApplyAnchor(Anchor);
        ApplySizeForState(IsExpanded);
    }

    public object? Body
    {
        get => GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string CollapsedGlyph
    {
        get => (string)GetValue(CollapsedGlyphProperty);
        set => SetValue(CollapsedGlyphProperty, value);
    }

    public string CollapsedTooltip
    {
        get => (string)GetValue(CollapsedTooltipProperty);
        set => SetValue(CollapsedTooltipProperty, value);
    }

    public bool IsExpanded
    {
        get => (bool)GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public GlassFloatAnchor Anchor
    {
        get => (GlassFloatAnchor)GetValue(AnchorProperty);
        set => SetValue(AnchorProperty, value);
    }

    public Visibility CollapsedVisibility
    {
        get => (Visibility)GetValue(CollapsedVisibilityProperty);
        private set => SetValue(CollapsedVisibilityProperty, value);
    }

    public Visibility ExpandedVisibility
    {
        get => (Visibility)GetValue(ExpandedVisibilityProperty);
        private set => SetValue(ExpandedVisibilityProperty, value);
    }

    public bool IsForcedSolid
    {
        get => (bool)GetValue(IsForcedSolidProperty);
        set => SetValue(IsForcedSolidProperty, value);
    }

    private static void OnIsExpandedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (GlassFloat)d;
        self.ApplySizeForState((bool)e.NewValue);
    }

    private static void OnAnchorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((GlassFloat)d).ApplyAnchor((GlassFloatAnchor)e.NewValue);

    private void ApplyAnchor(GlassFloatAnchor anchor)
    {
        HorizontalAlignment = anchor is GlassFloatAnchor.BottomLeft or GlassFloatAnchor.TopLeft
            ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        VerticalAlignment = anchor is GlassFloatAnchor.TopLeft or GlassFloatAnchor.TopRight
            ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        Margin = new Thickness(24);
    }

    private void ApplySizeForState(bool expanded)
    {
        CollapsedVisibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        ExpandedVisibility = expanded ? Visibility.Visible : Visibility.Collapsed;

        var duration = new Duration(TimeSpan.FromMilliseconds(200));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        double targetW = expanded ? 320 : 56;
        double targetH = expanded ? 400 : 56;
        BeginAnimation(WidthProperty,
            new DoubleAnimation(double.IsNaN(Width) ? targetW : Width, targetW, duration) { EasingFunction = ease });
        BeginAnimation(HeightProperty,
            new DoubleAnimation(double.IsNaN(Height) ? targetH : Height, targetH, duration) { EasingFunction = ease });
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var monitor = LiquidGlassRuntime.PerformanceMonitor;
        if (monitor is null) return;
        IsForcedSolid = monitor.IsReducedGlassRequested;
        _fpsHandler = (_, _) => Dispatcher.BeginInvoke(new Action(() =>
            IsForcedSolid = monitor.IsReducedGlassRequested));
        monitor.FpsChanged += _fpsHandler;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_fpsHandler is null) return;
        var monitor = LiquidGlassRuntime.PerformanceMonitor;
        if (monitor is not null) monitor.FpsChanged -= _fpsHandler;
        _fpsHandler = null;
    }

    private void Toggle_Click(object sender, RoutedEventArgs e) => IsExpanded = !IsExpanded;
}
