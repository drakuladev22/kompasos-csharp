using System.Windows;
using System.Windows.Controls;

namespace KompasOS.UI.Controls.HaulixShell;

/// <summary>
/// Kod-rəngli status pill: 22px hündürlük, 6px dot + Azərbaycanca label. Label boş
/// buraxılsa avtomatik <see cref="Kind"/>-in adına düşür (Aktiv/Diqqət/Problem/Gözləmə/
/// Məlumat). Fon və mətn tema-adaptivdir (Light/Dark üçün ayrı .Bg / .Fg cütü).
/// </summary>
public partial class StatusBadge : UserControl
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind),
        typeof(StatusKind),
        typeof(StatusBadge),
        new PropertyMetadata(StatusKind.Məlumat, OnKindChanged));

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label),
        typeof(string),
        typeof(StatusBadge),
        new PropertyMetadata(null, OnLabelChanged));

    public StatusBadge()
    {
        InitializeComponent();
        RefreshLabel();
    }

    public StatusKind Kind
    {
        get => (StatusKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    /// <summary>Explicit label; null/boş → Kind adı avtomatik yazılır.</summary>
    public string? Label
    {
        get => (string?)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <summary>Effektiv göstərilən label — testlər üçün açıqdır.</summary>
    public string EffectiveLabel => LabelText.Text ?? string.Empty;

    private static void OnKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is StatusBadge b) b.RefreshLabel();
    }

    private static void OnLabelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is StatusBadge b) b.RefreshLabel();
    }

    private void RefreshLabel()
    {
        // Konverter/bind bağlı olsa da, Label null gələndə enum adını fallback kimi yazırıq.
        // (Bind ilə IValueConverter-də enum→string alternativi də var, amma bu daha sadə və
        // dizayn-time preview-də də dərhal doğru göstərir.)
        LabelText.Text = string.IsNullOrWhiteSpace(Label) ? Kind.ToString() : Label!;
    }
}
