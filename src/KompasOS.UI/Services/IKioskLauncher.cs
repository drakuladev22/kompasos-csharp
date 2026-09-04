namespace KompasOS.UI.Services;

/// <summary>
/// Python `KompasApplication.start_kiosk()` çağırış nöqtəsi. Admin dashboard-dan
/// "Kiosk-ı başlat" düyməsi bunu chağırır. KioskWindow yeni instance açır və göstərir;
/// bağlandıqda admin shell açıq qalır (kiosk yalnız store terminal-də istifadə olunur).
/// </summary>
public interface IKioskLauncher
{
    void StartKiosk();
}
