using System.Linq;
using System.Windows;

namespace KompasOS.UI.Services;

/// <summary>
/// Modal Window-lar üçün təhlükəsiz owner set-i və mərkəzləşdirmə.
///
/// <para>
/// <b>NİYƏ HƏR MODAL BUNDAN KEÇMƏLİDİR — iki ayrı qüsur:</b>
/// </para>
///
/// <para>
/// <b>1) Çökmə.</b> <c>ConfirmRestoreWindow</c> bu helper-i yan keçib birbaşa
/// <c>Owner = Application.Current?.MainWindow</c> yazırdı. «Bərpa et» düyməsində proqram
/// ÇÖKÜRDÜ: <c>System.ArgumentException: Cannot set Owner property to itself</c> —
/// həmin anda <c>Application.MainWindow</c> elə yaradılmaqda olan pəncərənin ÖZÜ idi.
/// İstisna <c>AsyncRelayCommand</c>-in davamında dispatcher-ə çıxdığı üçün tutulmurdu və
/// prosesi öldürürdü.
/// </para>
///
/// <para>
/// <b>2) Dialoqlar mərkəzdə deyildi.</b> XAML-də <c>WindowStartupLocation="CenterOwner"</c>
/// yazılıb, lakin owner təyin OLUNMAYANDA WPF bu rejimi <c>Manual</c> kimi işlədir —
/// pəncərə <c>Left=0, Top=0</c>, yəni ekranın SOL-YUXARI küncünə düşür. Simptom «nə tam
/// ekranda, nə kiçildilmiş pəncərədə mərkəzdə deyil» idi. Ona görə owner tapılmayanda
/// burada açıq şəkildə <see cref="WindowStartupLocation.CenterScreen"/> qoyulur.
/// </para>
///
/// <para>
/// <b>Niyə əvvəlcə AKTİV pəncərə:</b> proqramda birdən çox top-level pəncərə ola bilər
/// (kiosk, Master panel). Həmişə <c>MainWindow</c>-a bağlasaydıq, kiosk tam ekranda ikən
/// dialoq onun ARXASINDA açılardı.
/// </para>
/// </summary>
public static class WindowOwnerHelper
{
    /// <summary>
    /// <paramref name="win"/> üçün owner seçir və mərkəzləşdirməni tənzimləyir.
    ///
    /// <para>
    /// Owner yalnız o halda təyin olunur ki, namizəd: (a) <c>null</c> deyil, (b) pəncərənin
    /// ÖZÜ deyil, (c) GÖRÜNƏNdir. Üçüncü şərt vacibdir: hələ göstərilməmiş pəncərəyə
    /// bağlamaq <c>InvalidOperationException</c> verir.
    /// </para>
    /// </summary>
    public static void SetOwnerToMainWindow(Window win)
    {
        if (win is null) return;

        var app = Application.Current;
        var owner = app?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && !ReferenceEquals(w, win))
                    ?? app?.MainWindow;

        if (owner is not null && !ReferenceEquals(owner, win) && owner.IsVisible)
        {
            win.Owner = owner;
            win.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            return;
        }

        // Owner yoxdur: `CenterOwner` bu halda sol-yuxarı künc deməkdir (bax sinif şərhi).
        win.WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }
}
