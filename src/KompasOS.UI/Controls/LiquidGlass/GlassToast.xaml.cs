using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace KompasOS.UI.Controls.LiquidGlass;

public enum ToastType { Info, Success, Warning, Error }

/// <summary>
/// Faza 8 — snackbar tərzi glass toast (pill radius, Shadow.Md). Sağ-alt küncdən slide-in,
/// <see cref="Duration"/> müddəti tut, sonra fade-out və <see cref="Dismissed"/> fire et.
/// Existing MaterialDesign snackbar-a rəqib deyil — glass tərzi istəyən view-lar üçün alternativdir.
/// </summary>
public partial class GlassToast : UserControl
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message), typeof(string), typeof(GlassToast), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DurationProperty = DependencyProperty.Register(
        nameof(Duration), typeof(TimeSpan), typeof(GlassToast),
        new PropertyMetadata(TimeSpan.FromSeconds(3)));

    public static readonly DependencyProperty ToastTypeProperty = DependencyProperty.Register(
        nameof(ToastType), typeof(ToastType), typeof(GlassToast),
        new PropertyMetadata(ToastType.Info, OnToastTypeChanged));

    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(Brush), typeof(GlassToast),
        new PropertyMetadata(Brushes.Transparent));

    public static readonly DependencyProperty ActionTextProperty = DependencyProperty.Register(
        nameof(ActionText), typeof(string), typeof(GlassToast),
        new PropertyMetadata(string.Empty, OnActionTextChanged));

    public static readonly DependencyProperty ActionVisibilityProperty = DependencyProperty.Register(
        nameof(ActionVisibility), typeof(Visibility), typeof(GlassToast),
        new PropertyMetadata(Visibility.Collapsed));

    public static readonly DependencyProperty ActionCommandProperty = DependencyProperty.Register(
        nameof(ActionCommand), typeof(ICommand), typeof(GlassToast), new PropertyMetadata(null));

    public static readonly DependencyProperty IsForcedSolidProperty = DependencyProperty.Register(
        nameof(IsForcedSolid), typeof(bool), typeof(GlassToast), new PropertyMetadata(false));

    private DispatcherTimer? _timer;
    private EventHandler<double>? _fpsHandler;
    private bool _dismissed;

    public GlassToast()
    {
        InitializeComponent();
        SubscribeToMonitor();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        UpdateAccent(ToastType);
    }

    /// <summary>Auto-dismiss timer-i başlat və slide-in animasiyasını ver. Tipik olaraq
    /// host toast-ı visual tree-yə əlavə edəndən dərhal sonra çağırılır (test-lərdə də).</summary>
    public void Show() => StartAutoDismissTimer();

    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public TimeSpan Duration
    {
        get => (TimeSpan)GetValue(DurationProperty);
        set => SetValue(DurationProperty, value);
    }

    public ToastType ToastType
    {
        get => (ToastType)GetValue(ToastTypeProperty);
        set => SetValue(ToastTypeProperty, value);
    }

    public Brush AccentBrush
    {
        get => (Brush)GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public string ActionText
    {
        get => (string)GetValue(ActionTextProperty);
        set => SetValue(ActionTextProperty, value);
    }

    public Visibility ActionVisibility
    {
        get => (Visibility)GetValue(ActionVisibilityProperty);
        private set => SetValue(ActionVisibilityProperty, value);
    }

    public ICommand? ActionCommand
    {
        get => (ICommand?)GetValue(ActionCommandProperty);
        set => SetValue(ActionCommandProperty, value);
    }

    public bool IsForcedSolid
    {
        get => (bool)GetValue(IsForcedSolidProperty);
        set => SetValue(IsForcedSolidProperty, value);
    }

    /// <summary>Toast tamamilə fade-out olub host-dan silinməli olduqda fire olur.</summary>
    public event EventHandler? Dismissed;

    private static void OnToastTypeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((GlassToast)d).UpdateAccent((ToastType)e.NewValue);

    private static void OnActionTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (GlassToast)d;
        self.ActionVisibility = string.IsNullOrEmpty(e.NewValue as string)
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateAccent(ToastType t)
    {
        // Tema-adaptiv brush istinadları — DynamicResource ilə tema keçidində avtomatik update.
        var key = t switch
        {
            ToastType.Success => "State.Success",
            ToastType.Warning => "State.Warning",
            ToastType.Error => "State.Danger",
            _ => "State.Info",
        };
        if (TryFindResource(key) is Brush b) AccentBrush = b;
    }

    private void SubscribeToMonitor()
    {
        if (_fpsHandler is not null) return;
        var monitor = LiquidGlassRuntime.PerformanceMonitor;
        if (monitor is null) return;
        IsForcedSolid = monitor.IsReducedGlassRequested;
        _fpsHandler = (_, _) => Dispatcher.BeginInvoke(new Action(() =>
            IsForcedSolid = monitor.IsReducedGlassRequested));
        monitor.FpsChanged += _fpsHandler;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeToMonitor();

        // Slide + fade in — sağdan 24px surüşür.
        var storyboard = new Storyboard();
        var slide = new DoubleAnimation(24, 0, new Duration(TimeSpan.FromMilliseconds(220)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var fade = new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(220)));
        RootGrid.RenderTransform = new TranslateTransform(24, 0);
        Storyboard.SetTarget(slide, RootGrid);
        Storyboard.SetTargetProperty(slide,
            new PropertyPath("RenderTransform.(TranslateTransform.X)"));
        Storyboard.SetTarget(fade, RootGrid);
        Storyboard.SetTargetProperty(fade, new PropertyPath(OpacityProperty));
        storyboard.Children.Add(slide);
        storyboard.Children.Add(fade);
        storyboard.Begin();

        StartAutoDismissTimer();
    }

    private void StartAutoDismissTimer()
    {
        _timer?.Stop();
        if (Duration <= TimeSpan.Zero) return;
        _timer = new DispatcherTimer { Interval = Duration };
        _timer.Tick += (_, _) => Dismiss();
        _timer.Start();
    }

    /// <summary>Fade-out edib Dismissed event-i fire et. Test-lər sınıq-şəkildə Dispose kimi işlədə bilər.</summary>
    public void Dismiss()
    {
        if (_dismissed) return;
        _dismissed = true;
        _timer?.Stop();
        _timer = null;

        // Fade-out yalnız vizual — Dismissed dərhal fire olunur ki, host toast-ı
        // ObservableCollection-dan çıxarsın; animasiya paralel işləyir.
        var fade = new DoubleAnimation(RootGrid.Opacity, 0, new Duration(TimeSpan.FromMilliseconds(180)));
        RootGrid.BeginAnimation(OpacityProperty, fade);
        Dismissed?.Invoke(this, EventArgs.Empty);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _timer?.Stop();
        _timer = null;
        if (_fpsHandler is null) return;
        var monitor = LiquidGlassRuntime.PerformanceMonitor;
        if (monitor is not null) monitor.FpsChanged -= _fpsHandler;
        _fpsHandler = null;
    }
}
