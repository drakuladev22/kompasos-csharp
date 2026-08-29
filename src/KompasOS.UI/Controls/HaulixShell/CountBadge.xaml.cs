using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace KompasOS.UI.Controls.HaulixShell;

/// <summary>
/// Notification count badge (bell/rozetk). 1 rəqəm — kiçik dairə, 2+ — pill formatı.
/// <see cref="Count"/> == 0 → tamamilə görünməz; <see cref="Max"/>-dan böyükdə "99+"
/// yazılır. Fon solid <see cref="Kind"/> rəngi (default Problem/qırmızı).
/// </summary>
public partial class CountBadge : UserControl
{
    public static readonly DependencyProperty CountProperty = DependencyProperty.Register(
        nameof(Count),
        typeof(int),
        typeof(CountBadge),
        new PropertyMetadata(0, OnChanged));

    public static readonly DependencyProperty MaxProperty = DependencyProperty.Register(
        nameof(Max),
        typeof(int),
        typeof(CountBadge),
        new PropertyMetadata(99, OnChanged));

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind),
        typeof(StatusKind),
        typeof(CountBadge),
        new PropertyMetadata(StatusKind.Problem, OnChanged));

    public CountBadge()
    {
        InitializeComponent();
        Refresh();
    }

    public int Count
    {
        get => (int)GetValue(CountProperty);
        set => SetValue(CountProperty, value);
    }

    public int Max
    {
        get => (int)GetValue(MaxProperty);
        set => SetValue(MaxProperty, value);
    }

    public StatusKind Kind
    {
        get => (StatusKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    /// <summary>Effektiv göstərilən mətn — test yoxlaması üçün.</summary>
    public string EffectiveText => Text.Text ?? string.Empty;

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is CountBadge b) b.Refresh();
    }

    private void Refresh()
    {
        if (Count <= 0)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        Visibility = Visibility.Visible;
        Text.Text = Count > Max
            ? Max.ToString(CultureInfo.InvariantCulture) + "+"
            : Count.ToString(CultureInfo.InvariantCulture);

        var brush = TryFindResource("Status." + Kind) as Brush;
        Bg.Background = brush;
    }
}
