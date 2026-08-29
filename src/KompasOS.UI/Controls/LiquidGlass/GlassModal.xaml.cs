using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media.Animation;

namespace KompasOS.UI.Controls.LiquidGlass;

/// <summary>
/// Faza 8 — glass modal. Full-screen scrim + mərkəzləşmiş glass panel + başlıq.
/// Grid overlay-də host olunur, açılış: fade+scale 200ms. Scrim kliki və ya
/// <see cref="CloseCommand"/> Visibility=Collapsed edir + <see cref="Closing"/> fire edir.
/// </summary>
[ContentProperty(nameof(Body))]
public partial class GlassModal : UserControl
{
    public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(
        nameof(Body), typeof(object), typeof(GlassModal), new PropertyMetadata(null));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(GlassModal),
        new PropertyMetadata(string.Empty, OnTitleChanged));

    public static readonly DependencyProperty TitleVisibilityProperty = DependencyProperty.Register(
        nameof(TitleVisibility), typeof(Visibility), typeof(GlassModal),
        new PropertyMetadata(Visibility.Collapsed));

    public static readonly DependencyProperty CloseCommandProperty = DependencyProperty.Register(
        nameof(CloseCommand), typeof(ICommand), typeof(GlassModal), new PropertyMetadata(null));

    public static readonly DependencyProperty IsForcedSolidProperty = DependencyProperty.Register(
        nameof(IsForcedSolid), typeof(bool), typeof(GlassModal), new PropertyMetadata(false));

    private EventHandler<double>? _fpsHandler;

    public GlassModal()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;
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

    public Visibility TitleVisibility
    {
        get => (Visibility)GetValue(TitleVisibilityProperty);
        private set => SetValue(TitleVisibilityProperty, value);
    }

    public ICommand? CloseCommand
    {
        get => (ICommand?)GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
    }

    public bool IsForcedSolid
    {
        get => (bool)GetValue(IsForcedSolidProperty);
        set => SetValue(IsForcedSolidProperty, value);
    }

    /// <summary>Scrim klik və ya explicit Close çağırışında fire olur (host handler-i icra edir).</summary>
    public event EventHandler? Closing;

    private static void OnTitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (GlassModal)d;
        self.TitleVisibility = string.IsNullOrWhiteSpace(e.NewValue as string)
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var monitor = LiquidGlassRuntime.PerformanceMonitor;
        if (monitor is not null)
        {
            IsForcedSolid = monitor.IsReducedGlassRequested;
            _fpsHandler = (_, _) => Dispatcher.BeginInvoke(new Action(() =>
                IsForcedSolid = monitor.IsReducedGlassRequested));
            monitor.FpsChanged += _fpsHandler;
        }

        // Açılış animasiyası — 200ms fade + soft scale. Anim.ModalOpen bento-controls
        // agenti fayla yazdıqda oradan istifadə olunur; yoxdursa local olaraq işə salırıq.
        var fade = new DoubleAnimation(0.0, 1.0, new Duration(TimeSpan.FromMilliseconds(200)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        RootGrid.BeginAnimation(OpacityProperty, fade);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_fpsHandler is null) return;
        var monitor = LiquidGlassRuntime.PerformanceMonitor;
        if (monitor is not null) monitor.FpsChanged -= _fpsHandler;
        _fpsHandler = null;
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if ((bool)e.NewValue)
        {
            RootGrid.Opacity = 0;
            RootGrid.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0.0, 1.0, new Duration(TimeSpan.FromMilliseconds(200))));
        }
    }

    private void Scrim_MouseDown(object sender, MouseButtonEventArgs e)
    {
        Close();
    }

    /// <summary>Modal-ı bağla — Visibility=Collapsed + CloseCommand + Closing event.</summary>
    public void Close()
    {
        Closing?.Invoke(this, EventArgs.Empty);
        var cmd = CloseCommand;
        if (cmd is not null && cmd.CanExecute(null)) cmd.Execute(null);
        Visibility = Visibility.Collapsed;
    }
}
