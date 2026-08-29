using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MaterialDesignThemes.Wpf;

namespace KompasOS.UI.Controls.HaulixShell;

/// <summary>
/// KPI/analytics trend delta: ↑/↓/→ + faiz. <see cref="Percent"/> mənfi göndərilsə
/// <see cref="Direction"/> avtomatik <see cref="TrendKind.Down"/>-a çevrilir; 0 → Flat.
/// </summary>
public partial class TrendBadge : UserControl
{
    public static readonly DependencyProperty DirectionProperty = DependencyProperty.Register(
        nameof(Direction),
        typeof(TrendKind),
        typeof(TrendBadge),
        new PropertyMetadata(TrendKind.Flat, OnDirectionChanged));

    public static readonly DependencyProperty PercentProperty = DependencyProperty.Register(
        nameof(Percent),
        typeof(double),
        typeof(TrendBadge),
        new PropertyMetadata(0.0, OnPercentChanged));

    public static readonly DependencyProperty ShowIconProperty = DependencyProperty.Register(
        nameof(ShowIcon),
        typeof(bool),
        typeof(TrendBadge),
        new PropertyMetadata(true, OnShowIconChanged));

    public TrendBadge()
    {
        InitializeComponent();
        Refresh();
    }

    public TrendKind Direction
    {
        get => (TrendKind)GetValue(DirectionProperty);
        set => SetValue(DirectionProperty, value);
    }

    public double Percent
    {
        get => (double)GetValue(PercentProperty);
        set => SetValue(PercentProperty, value);
    }

    public bool ShowIcon
    {
        get => (bool)GetValue(ShowIconProperty);
        set => SetValue(ShowIconProperty, value);
    }

    /// <summary>Percent-dən çıxarılan effektiv istiqamət — testlərin oxuduğu dəyər.</summary>
    public TrendKind EffectiveDirection { get; private set; } = TrendKind.Flat;

    private static void OnDirectionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TrendBadge b) b.Refresh();
    }
    private static void OnPercentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TrendBadge b) b.Refresh();
    }
    private static void OnShowIconChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TrendBadge b) b.TrendIcon.Visibility = ((bool)e.NewValue) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Refresh()
    {
        // Percent → Direction override: mənfi=Down, sıfır=Flat, müsbət Direction dəyərini saxlayır
        // (istifadəçi açıqça Direction=Up verib faizi 5-də saxlaya bilər — o hal Up olaraq qalır).
        var effective = Direction;
        if (Percent < 0) effective = TrendKind.Down;
        else if (Percent == 0) effective = TrendKind.Flat;
        EffectiveDirection = effective;

        TrendIcon.Kind = effective switch
        {
            TrendKind.Up => PackIconKind.ArrowUp,
            TrendKind.Down => PackIconKind.ArrowDown,
            _ => PackIconKind.ArrowRight,
        };

        var brushKey = effective switch
        {
            TrendKind.Up => "Trend.Up",
            TrendKind.Down => "Trend.Down",
            _ => "Trend.Flat",
        };
        var brush = TryFindResource(brushKey) as Brush;
        TrendIcon.Foreground = brush;
        PercentText.Foreground = brush;

        // Mütləq qiymət (mənfi işarə ox istiqamətindədir) — "-5.2%" əvəzinə "5.2%".
        PercentText.Text = System.Math.Abs(Percent).ToString("F1", CultureInfo.InvariantCulture) + "%";
        TrendIcon.Visibility = ShowIcon ? Visibility.Visible : Visibility.Collapsed;
    }
}
