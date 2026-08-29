using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// İşçi avatar kontrolu. Şəkil varsa dairə şəklində göstərilir; yoxdursa 2 hərflik
/// initials rəngli fon üzərinə çəkilir. Fon rəngi initials-in stabil hash-indən
/// palet-dən seçilir ki, eyni ad UI-nin hər yerində eyni rəngdə görünsün.
/// </summary>
public partial class AvatarControl : UserControl
{
    public static readonly DependencyProperty ImageSourceProperty = DependencyProperty.Register(
        nameof(ImageSource),
        typeof(ImageSource),
        typeof(AvatarControl),
        new PropertyMetadata(null, OnImageSourceChanged));

    public static readonly DependencyProperty InitialsProperty = DependencyProperty.Register(
        nameof(Initials),
        typeof(string),
        typeof(AvatarControl),
        new PropertyMetadata(string.Empty, OnInitialsChanged));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size),
        typeof(double),
        typeof(AvatarControl),
        new PropertyMetadata(48.0, OnSizeChanged));

    public static readonly DependencyProperty BackgroundColorProperty = DependencyProperty.Register(
        nameof(BackgroundColor),
        typeof(Brush),
        typeof(AvatarControl),
        new PropertyMetadata(null, OnBackgroundColorChanged));

    // Palet: Brand.Amber + Teal variantları + Navy pastel əkslikləri. Initials hash-i modulo
    // bu palet — beləliklə eyni ad hər yerdə eyni rəngdə görünür.
    private static readonly Color[] _palette =
    {
        Color.FromRgb(0xF5, 0xA6, 0x23), // Brand Amber
        Color.FromRgb(0x2D, 0xD4, 0xBF), // Teal Light
        Color.FromRgb(0x13, 0x4E, 0x4A), // Teal Dark
        Color.FromRgb(0x0B, 0x1D, 0x3A), // Navy
        Color.FromRgb(0x1B, 0x5E, 0x9E), // Info blue
        Color.FromRgb(0x1E, 0x7A, 0x46), // Success green
        Color.FromRgb(0x9A, 0x5F, 0x00), // Accent dark
        Color.FromRgb(0x7C, 0x3A, 0xED), // Purple
    };

    public AvatarControl()
    {
        InitializeComponent();
        UpdateFontSize();
    }

    public ImageSource? ImageSource
    {
        get => (ImageSource?)GetValue(ImageSourceProperty);
        set => SetValue(ImageSourceProperty, value);
    }

    public string Initials
    {
        get => (string)GetValue(InitialsProperty);
        set => SetValue(InitialsProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public Brush? BackgroundColor
    {
        get => (Brush?)GetValue(BackgroundColorProperty);
        set => SetValue(BackgroundColorProperty, value);
    }

    private static void OnImageSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AvatarControl c) c.ApplyImage();
    }

    private static void OnInitialsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AvatarControl c) c.ApplyInitials();
    }

    private static void OnSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AvatarControl c) c.UpdateFontSize();
    }

    private static void OnBackgroundColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AvatarControl c) c.ApplyInitials();
    }

    private void ApplyImage()
    {
        if (ImageSource is null)
        {
            PhotoEllipse.Visibility = Visibility.Collapsed;
            PhotoEllipse.Fill = null;
            InitialsBackground.Visibility = Visibility.Visible;
            InitialsText.Visibility = Visibility.Visible;
            return;
        }

        PhotoEllipse.Fill = new ImageBrush(ImageSource) { Stretch = Stretch.UniformToFill };
        PhotoEllipse.Visibility = Visibility.Visible;
        InitialsBackground.Visibility = Visibility.Collapsed;
        InitialsText.Visibility = Visibility.Collapsed;
    }

    private void ApplyInitials()
    {
        var normalized = NormalizeInitials(Initials);
        InitialsText.Text = normalized;
        InitialsBackground.Fill = BackgroundColor ?? new SolidColorBrush(PickPaletteColor(normalized));
    }

    private void UpdateFontSize()
    {
        // Text ölçüsü avatar diametr-inin ≈40%-i — vizual olaraq mərkəzləşmiş görünür.
        InitialsText.FontSize = Math.Max(10, Size * 0.4);
    }

    /// <summary>
    /// Adı 2 hərflik böyük-hərfli initials-ə çevirir: "Cavid Məmmədov" → "CM",
    /// "Ayan" → "AY", "" → "?". Boşluqla ayrılmış ilk 2 sözün ilk hərfi götürülür;
    /// yalnız bir söz varsa ilk 2 hərfi istifadə olunur.
    /// </summary>
    private static string NormalizeInitials(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "?";
        raw = raw.Trim();
        // İstifadəçi artıq "CM" göndəribsə (2 hərf), olduğu kimi qaytar.
        if (raw.Length <= 2 && raw.All(char.IsLetter))
            return raw.ToUpperInvariant();

        var parts = raw.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
            return string.Concat(parts[0][0], parts[1][0]).ToUpperInvariant();

        return parts[0].Length >= 2
            ? parts[0].Substring(0, 2).ToUpperInvariant()
            : parts[0].ToUpperInvariant();
    }

    private static Color PickPaletteColor(string initials)
    {
        // FNV-1a 32-bit hash — stabil, deterministik, Random istifadə etmirik.
        // Random olsa ad hər frame-də fərqli rəngə düşərdi.
        unchecked
        {
            const uint offset = 2166136261;
            const uint prime = 16777619;
            uint hash = offset;
            foreach (var ch in initials)
            {
                hash ^= ch;
                hash *= prime;
            }
            return _palette[hash % (uint)_palette.Length];
        }
    }
}
