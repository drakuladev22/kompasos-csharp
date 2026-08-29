using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;

namespace KompasOS.UI.Controls;

/// <summary>true→244 (expanded), false→64 (collapsed) — SPEC layout sabitləri</summary>
public sealed class BoolToSidebarWidthConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? 244.0 : 64.0;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>true→Visible, false→Collapsed. ConverterParameter=Invert tərsinə çevirir.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var b = value is true;
        if (parameter is string s && string.Equals(s, "Invert", StringComparison.OrdinalIgnoreCase))
            b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is Visibility v && v == Visibility.Visible;
}

/// <summary>Boolean-ı tərsinə çevirir. IsEnabled="{Binding IsBusy, Converter=BoolInverse}" — busy olanda disable.</summary>
public sealed class BoolInverseConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b ? !b : true;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b ? !b : true;
}

/// <summary>PIN sətrini nöqtələrə çevirir: "1234" → "● ● ● ●". Boş PIN üçün "•" placeholder.</summary>
public sealed class PinToDotsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var s = value as string ?? string.Empty;
        if (s.Length == 0) return "─ ─ ─ ─";
        return string.Join(' ', Enumerable.Repeat("●", s.Length));
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>"true"/"false" (any-case) ↔ bool. Digər dəyərlər false.</summary>
public sealed class StringToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is string s && bool.TryParse(s, out var b) && b;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b ? (b ? "true" : "false") : "false";
}

/// <summary>
/// Sıra üçün <see cref="Visibility"/>: dəyər <c>ConverterParameter</c>-ə uyğun operator ilə uyğun
/// gəlirsə Visible, yoxsa Collapsed. Parametr formatı: <c>"eq:4"</c>, <c>"gt:0"</c>, <c>"lt:4"</c>,
/// <c>"gte:1"</c>, <c>"lte:3"</c>. Kill-switch wizard-inin addım-şərtli görünüşü üçün yazılıb.
/// </summary>
public sealed class IntCompareToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not int i || parameter is not string spec) return Visibility.Collapsed;
        var parts = spec.Split(':', 2);
        if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var target))
            return Visibility.Collapsed;
        var match = parts[0].ToLowerInvariant() switch
        {
            "eq" => i == target,
            "gt" => i > target,
            "lt" => i < target,
            "gte" => i >= target,
            "lte" => i <= target,
            _ => false,
        };
        return match ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>
/// Sadə bərabərlik yoxlaması → bool (məs. <see cref="System.Windows.Controls.Button.IsEnabled"/>
/// üçün). Parametr int və ya string ola bilər; hər iki tərəf <c>InvariantCulture</c> ilə string-ə
/// çevrilir və müqayisə olunur — beləliklə <c>ConverterParameter="0"</c> həm string, həm int üçün
/// işləyir.
/// </summary>
public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var left = System.Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        var right = System.Convert.ToString(parameter, CultureInfo.InvariantCulture) ?? string.Empty;
        return string.Equals(left, right, StringComparison.Ordinal);
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>null/empty → Collapsed, əks halda Visible</summary>
public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is string s && !string.IsNullOrWhiteSpace(s) ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}
