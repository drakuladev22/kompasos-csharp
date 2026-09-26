using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace KompasOS.UI.Controls;

/// <summary>
/// DİALOQ PƏNCƏRƏSİNİN ÖZÜNÜ YUVARLAQ EDİR — kartın arxasında qara düzbucaqlı qalmasın deyə.
///
/// <para>
/// <b>Qüsur (sahibin şikayəti, 2026-09-26):</b> «alert box-ların qırağındakı qara background
/// box-ları yığışdır; bəzilərində kvadrat qalıb — simmetrik et, oval-dırsa qıraqlar oval».
/// Səbəb: dialoq pəncərəsi QƏSDƏN opaqdır (aşağıya bax), içindəki kart isə 20–24px radiuslu
/// idi. Pəncərə düzbucaqlı olduğu üçün kartın dörd küncündə pəncərənin tünd fonu görünürdü;
/// bəzi dialoqlarda isə kartın ətrafında 16–28px boşluq vardı və o da tünd zolaq kimi
/// görünürdü. XAML şərhləri «DWM yuvarlaq künc» deyirdi, lakin həmin çağırış heç yerdə
/// YOX idi — yəni yuvarlaqlıq heç vaxt işə düşməmişdi.
/// </para>
///
/// <para>
/// <b>Həll: yuvarlaqlığı pəncərənin özü daşıyır, kart yox.</b> Windows 11 DWM-dən
/// <c>DWMWCP_ROUND</c> istənilir — sistem pəncərəni 8px radiusla kəsir (Fluent 2
/// ContentDialog radiusu), 1px haşiyəni də o çəkir. Kart artıq pəncərəni tam doldurur və öz
/// radiusu/haşiyəsi yoxdur: iki radius (kartın və pəncərənin) üst-üstə düşmədikdə küncdə yenə
/// fon zolağı qalardı.
/// </para>
///
/// <para>
/// <b><c>AllowsTransparency</c> niyə yol DEYİL:</b> şəffaf pəncərədə kartın öz radiusu
/// kifayət edərdi, lakin WPF şəffaf pəncərədə ClearType-ı tamamilə söndürür — mətn boz
/// antialias ilə «yayılmış» görünür (sahibin «hər şey piksel-pikseldir» qeydinin ölçülmüş
/// səbəbi, 2026-09-21). DWM kəsimi opaq pəncərədə işləyir və mətnə toxunmur.
/// </para>
///
/// <para>
/// <b>Windows 10:</b> atribut orada yoxdur, çağırış xəta kodu qaytarır və pəncərə
/// düzbucaqlı qalır — kart pəncərəni tam doldurduğu üçün bu da SİMMETRİKDİR, yalnız künc
/// dairəvi deyil. Xəta proqramı dayandırmır.
/// </para>
/// </summary>
public static class RoundedDialogWindow
{
    // dwmapi.h — Windows 11 (22000+) atributları.
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;

    /// <summary>Haşiyə rəngi bu tema açarından oxunur — kartın əvvəlki haşiyəsi ilə eyni ton.</summary>
    internal const string BorderColorKey = "Glass.BorderColor";

    public static readonly DependencyProperty EnableProperty =
        DependencyProperty.RegisterAttached(
            "Enable", typeof(bool), typeof(RoundedDialogWindow),
            new PropertyMetadata(false, OnEnableChanged));

    public static void SetEnable(DependencyObject element, bool value) => element.SetValue(EnableProperty, value);
    public static bool GetEnable(DependencyObject element) => (bool)element.GetValue(EnableProperty);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static void OnEnableChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Window window) return;

        window.SourceInitialized -= OnSourceInitialized;
        if (e.NewValue is not true) return;

        // XAML atributu HWND yaranmazdan əvvəl oxunur; kodla sonradan qoşulsa isə HWND
        // artıq mövcud ola bilər — hər iki halı qarşılayırıq.
        if (new WindowInteropHelper(window).Handle != IntPtr.Zero) Apply(window);
        else window.SourceInitialized += OnSourceInitialized;
    }

    private static void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is not Window window) return;
        window.SourceInitialized -= OnSourceInitialized;
        Apply(window);
    }

    private static void Apply(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            var corner = DwmwcpRound;
            var hr = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
            if (hr != 0)
            {
                System.Diagnostics.Trace.WriteLine($"[RoundedDialogWindow] künc atributu dəstəklənmir hr=0x{hr:X8}");
                return;
            }

            if (window.TryFindResource(BorderColorKey) is Color color)
            {
                var colorRef = ToColorRef(color);
                DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref colorRef, sizeof(int));
            }
        }
        catch (DllNotFoundException ex)
        {
            // Görünüş bəzəyidir — dwmapi yoxdursa dialoq yenə açılmalıdır.
            System.Diagnostics.Trace.WriteLine($"[RoundedDialogWindow] {ex.Message}");
        }
        catch (EntryPointNotFoundException ex)
        {
            System.Diagnostics.Trace.WriteLine($"[RoundedDialogWindow] {ex.Message}");
        }
    }

    /// <summary>Win32 COLORREF: <c>0x00BBGGRR</c> — WPF-in ARGB sırasının əksi.</summary>
    internal static int ToColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);
}
