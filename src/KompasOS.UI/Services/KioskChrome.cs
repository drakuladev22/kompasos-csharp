using System;
using System.Linq;
using System.Windows;

namespace KompasOS.UI.Services;

/// <summary>
/// Kiosk pəncərəsinin iki iş rejimi.
///
/// <para>
/// <b>Niyə iki rejim var:</b> əvvəl kiosk YALNIZ bir cür açılırdı — çərçivəsiz, tam ekran,
/// həmişə-üstdə, taskbar-da görünməyən və bağlanması bloklanmış pəncərə. Həmin forma
/// xüsusi mağaza terminalı üçün düşünülmüşdü, lakin onu açan YEGANƏ yol admin panelindəki
/// «Kiosk-ı başlat» düyməsidir. Nəticədə CEO/HR öz iş kompüterində düyməyə basan kimi
/// maşın faktiki olaraq ələ keçirilirdi: geri qayıtmaq üçün nə taskbar düyməsi, nə başlıq
/// zolağı vardı, Alt+F4 ləğv olunurdu, Task Manager isə kioskun ALTINDA açılırdı.
/// </para>
///
/// <para>
/// Rejim tenant parametri (<c>system_limits</c>) DEYİL və ola da bilməz: «bu maşın xüsusi
/// terminaldır?» sualı HƏMİN maşına aiddir. Root parametri olsaydı, onu açan kimi
/// şəbəkədəki bütün kompüterlər — CEO-nun noutbuku daxil — kilidlənərdi.
/// </para>
/// </summary>
public enum KioskChromeMode
{
    /// <summary>
    /// Proqramın içindən açılan kiosk — adi pəncərə: başlıq zolağı, minimize/close
    /// düymələri var və bağlanması bloklanmır.
    /// </summary>
    Windowed,

    /// <summary>
    /// Xüsusi mağaza terminalı (<c>KompasOS.UI.exe --kiosk</c>) — çərçivəsiz, ölçüsü
    /// dəyişməz; işçi pəncərəni bağlaya bilmir, çıxış yalnız Ctrl+Shift+Q ilədir.
    /// </summary>
    Terminal,
}

/// <summary>
/// Kiosk pəncərəsinin pəncərə-səviyyəli davranışı — <see cref="KioskChromeMode"/> ilə seçilir.
///
/// <para>
/// <b><c>Topmost</c> burada YOXDUR və heç bir rejimdə təyin edilmir.</b> Tətbiq səviyyəsində
/// «həmişə üstdə» Ctrl+Alt+Del, Ctrl+Shift+Esc və ya Win qısayollarını BLOKLAYA bilmir —
/// yalnız nəticəsini gizlədir. Yəni o bayraq təhlükəsizlik qazandırmırdı, sadəcə işləyən
/// maşını donmuş göstərirdi. Həqiqi kiosk kilidi əməliyyat sistemi səviyyəsindədir
/// (Windows Assigned Access / Shell Launcher), pəncərə bayrağı deyil.
/// </para>
///
/// <para>
/// <see cref="ShowInTaskbar"/> hər iki rejimdə <c>true</c>-dur: başlıq zolağı olmayan
/// pəncərədə taskbar düyməsi geri qayıtmağın YEGANƏ yoludur. Əvvəl hər ikisi söndürülmüşdü,
/// yəni pəncərədən çıxmaq mümkün olsa belə, ona qayıtmaq mümkün deyildi.
/// </para>
/// </summary>
public sealed record KioskChrome(
    WindowStyle WindowStyle,
    ResizeMode ResizeMode,
    bool ShowInTaskbar,
    bool BlockClose)
{
    /// <summary>
    /// Maşının xüsusi mağaza terminalı olduğunu bildirən əmr sətri bayrağı. Terminalın
    /// qısayolu/autostart-ı bu bayraqla qurulur; adi iş kompüterində verilmir.
    /// </summary>
    public const string TerminalSwitch = "--kiosk";

    /// <summary>
    /// Proses arqumentlərindən rejimi çıxarır. Bayraq YOXDURSA nəticə
    /// <see cref="KioskChromeMode.Windowed"/>-dir — yəni səhv/çatışmayan arqument maşını
    /// heç vaxt kilidləmir.
    /// </summary>
    public static KioskChromeMode ModeFromArgs(string[]? args)
        => args is not null
           && args.Any(a => string.Equals(a, TerminalSwitch, StringComparison.OrdinalIgnoreCase))
            ? KioskChromeMode.Terminal
            : KioskChromeMode.Windowed;

    /// <summary>Rejimə uyğun pəncərə davranışı.</summary>
    public static KioskChrome For(KioskChromeMode mode) => mode switch
    {
        // Mağaza terminalı: işçi çıxa bilmir (çərçivə yox, bağlanma bloklanıb), lakin
        // əməliyyat sistemi əlçatan qalır — taskbar düyməsi var, pəncərə üstdə deyil.
        KioskChromeMode.Terminal => new KioskChrome(
            WindowStyle: WindowStyle.None,
            ResizeMode: ResizeMode.NoResize,
            ShowInTaskbar: true,
            BlockClose: true),

        // Proqramın içindən açılan kiosk: adi pəncərə. Admin gizli qısayol öyrənməyə
        // məcbur qalmır — «×» və Alt+F4 işləyir (təsdiq soruşulur, bax KioskWindow).
        _ => new KioskChrome(
            WindowStyle: WindowStyle.SingleBorderWindow,
            ResizeMode: ResizeMode.CanResize,
            ShowInTaskbar: true,
            BlockClose: false),
    };
}
