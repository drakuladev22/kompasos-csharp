using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using KompasOS.Core.Domain.Support;
using KompasOS.UI.Controls.HaulixShell;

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

/// <summary>
/// İki string dəyəri müqayisə edir; bərabərdirlərsə <c>Visibility.Visible</c>, əks halda
/// <c>Visibility.Collapsed</c>. Sidebar-da aktiv item-in accent bar və subtle fon-un dinamik
/// göstərilməsi üçün: <c>values[0]=NavItem.Route</c>, <c>values[1]=Shell.CurrentRoute</c>.
/// </summary>
public sealed class RouteEqualsToVisibilityConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is null || values.Length < 2) return Visibility.Collapsed;
        var a = values[0] as string;
        var b = values[1] as string;
        return string.Equals(a, b, StringComparison.Ordinal)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>
/// Aktiv routes üçün Foreground fırçası: aktivdirsə <c>Nav.ActiveText</c>, deyilsə
/// <c>Text.Primary</c>. Palet açarları FrameworkElement resurs zəncirindən oxunur ki, tema
/// keçidi anında yenilənsin.
/// </summary>
public sealed class RouteEqualsToForegroundConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is null || values.Length < 3) return DependencyProperty.UnsetValue;
        var routeSelf = values[0] as string;
        var routeCurrent = values[1] as string;
        var host = values[2] as FrameworkElement;
        var key = string.Equals(routeSelf, routeCurrent, StringComparison.Ordinal)
            ? "Nav.ActiveText"
            : "Text.Primary";
        return host?.TryFindResource(key) ?? DependencyProperty.UnsetValue;
    }
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>
/// null/empty → Collapsed, əks halda Visible. <c>ConverterParameter=«Invert»</c> tərsinə
/// çevirir — «status mətni BOŞDURSA normal məzmunu göstər» naxışı üçün (məs. kiosk kartları:
/// mətn dolu olanda səbəb görünür, normal məzmun gizlənir).
/// </summary>
public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var hasText = value is string s && !string.IsNullOrWhiteSpace(s);
        if (parameter is string p && string.Equals(p, "Invert", StringComparison.OrdinalIgnoreCase))
            hasText = !hasText;
        return hasText ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>
/// Sayı sıfır olduqda <see cref="Visibility.Visible"/> (məs. EmptyState kartını görsətmək),
/// sıfır olmayanda Collapsed. Bind mənbəyi <see cref="System.Collections.ICollection"/>
/// (məs. <see cref="System.Collections.ObjectModel.ObservableCollection{T}"/>-in <c>Count</c>)
/// yaxud birbaşa int/long dəyər ola bilər. ConverterParameter=«Invert» tərsinə çevirir
/// (data varsa Visible — məs. real siyahını göstərmək).
/// </summary>
public sealed class ZeroToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        long count = value switch
        {
            null => 0,
            int i => i,
            long l => l,
            System.Collections.ICollection c => c.Count,
            _ => System.Convert.ToInt64(value, CultureInfo.InvariantCulture),
        };
        var isZero = count == 0;
        if (parameter is string s && string.Equals(s, "Invert", StringComparison.OrdinalIgnoreCase))
            isZero = !isZero;
        return isZero ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>
/// Ad → 2 hərfli inisial (Avatar üçün fallback): «Rəşad Əliyev» → «RƏ», tək sözlü
/// «Kompas» → «K». Boş / null dəyər üçün boş sətir qaytarır. Diakritikaları saxlayır
/// (Azərbaycan hərfləri Ə, İ, Ö, Ü, Ş, Ç dəyişilmir) və `ToUpper(culture)` istifadə edir
/// ki, `i` → `İ` səhv qalxımı olmasın (invariant culture Turkic-safe deyil).
/// </summary>
public sealed class NameToInitialsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var name = value as string;
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var parts = name.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return string.Empty;
        var azCulture = CultureInfo.GetCultureInfo("az-Latn-AZ");
        if (parts.Length == 1)
            return parts[0][..1].ToUpper(azCulture);
        return (parts[0][..1] + parts[^1][..1]).ToUpper(azCulture);
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>
/// Haulix <see cref="StatusKind"/> → pill fon fırçası. Palet açarları
/// <c>Status.{Kind}.Bg</c>. Rezolyusiya <see cref="Application.Current"/> resurs
/// zəncirindən oxunur — Light/Dark keçidində fırça obyekti yenidən oxunur, ona görə
/// mövcud tema-adaptivliyi pozmur.
/// </summary>
public sealed class KindToStatusBgConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => ResolveKindBrush(value, ".Bg") ?? DependencyProperty.UnsetValue;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();

    internal static Brush? ResolveKindBrush(object? value, string suffix)
    {
        if (value is not StatusKind k) return null;
        var key = "Status." + k + suffix;
        if (Application.Current?.TryFindResource(key) is Brush b) return b;
        return null;
    }
}

/// <summary>
/// Haulix <see cref="StatusKind"/> → mətn fırçası. Palet açarları <c>Status.{Kind}.Fg</c>
/// (Light-də tünd, Dark-da açıq variant); .Bg cütü ilə birlikdə WCAG AA-nı saxlayır.
/// </summary>
public sealed class KindToStatusFgConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => KindToStatusBgConverter.ResolveKindBrush(value, ".Fg") ?? DependencyProperty.UnsetValue;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>
/// Dəstək süzgəclərindəki enum dəyərlərinin AZƏRBAYCANCA adı.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>ComboBox</c> element kimi <c>SupportChannel?</c> və
/// <c>SupportTicketStatus?</c> saxlayır və şablonsuz <c>ToString()</c> çağırır — ekranda
/// «Open», «WaitingCustomer», «Technical» görünürdü. CLAUDE.md §4 bütün istifadəçi
/// mətnlərinin Azərbaycanca olmasını tələb edir.
/// </para>
///
/// <para>
/// <b><c>null</c> = «Hamısı»</b> — süzgəc siyahılarının birinci elementi qəsdən boşdur
/// (süzgəc yoxdur), lakin boş sətir istifadəçiyə heç nə demir.
/// </para>
/// </summary>
public sealed class SupportEnumToAzConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        null => "Hamısı",
        KompasOS.Core.Domain.Support.SupportChannel c => c.SectionTitleAz(),
        KompasOS.Core.Domain.Support.SupportTicketStatus s => s.LabelAz(),
        _ => value.ToString() ?? string.Empty,
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException("Süzgəc etiketi yalnız göstəriş üçündür.");
}

/// <summary>
/// <c>0</c> ⇄ boş mətn. «Dəyər verilməyib» halını rəqəm xanasında BOŞ göstərmək üçündür.
///
/// <para>
/// <b>Niyə lazımdır:</b> KPI balında <c>0</c> «bal verilməyib» deməkdir (icazəli aralıq
/// 1–5-dir). Xanada «0» görünsəydi, qiymətləndirən onu VERİLMİŞ ən aşağı bal kimi
/// oxuyardı. Tərs istiqamət də vacibdir: xananı təmizləmək <c>int</c> bağlantısında
/// çevirmə xətası verir və dəyər köhnə qalır — yəni səhv yazılmış balı silmək mümkün
/// olmazdı. Burada boş mətn açıq şəkildə <c>0</c>-a qayıdır.
/// </para>
/// </summary>
public sealed class ZeroToEmptyConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is int i && i != 0 ? i.ToString(CultureInfo.InvariantCulture) : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var raw = (value as string)?.Trim();
        if (string.IsNullOrEmpty(raw)) return 0;
        return int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            // Buraya normalda çatılmır — `NumericRangeInput` rəqəm olmayanı onsuz da
            // xanaya buraxmır. Çatılarsa köhnə dəyəri saxlamaq ən pis nəticədir
            // (ekranda bir rəqəm, modeldə başqası), ona görə «verilməyib»-ə qayıdılır.
            : 0;
    }
}

/// <summary>
/// <c>null</c> → görünür, dolu → gizli. «Məzmun yoxdur» yazısını göstərmək üçündür.
///
/// <para>
/// <b>Niyə mövcud <c>StringNotEmptyToVisibility</c> kifayət etmir:</b> o, yalnız mətnlə
/// işləyir. Burada mənbə <c>BitmapSource</c>-dur (kamera kadrı) və şəkil olmayanda
/// istifadəçiyə səbəb yazılmalıdır — boş çərçivə «kamera işləmir» ilə «hələ kadr
/// alınmayıb» arasındakı fərqi göstərmir.
/// </para>
/// </summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is null ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException("Yalnız göstəriş üçündür.");
}
