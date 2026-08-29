namespace KompasOS.Infrastructure.Preferences;

/// <summary>
/// Tema seçimini davamlı saxlayır (yenidən açılışdan sonra bərpa üçün).
/// Zədələnmiş fayl → sükut icrası <see cref="ThemeMode.System"/> qaytarır
/// (istifadəçi qarşısına səhv çıxarmadan defolt davranışa keçir).
/// </summary>
public interface IThemeSettingsStore
{
    ThemeMode Load();
    void Save(ThemeMode mode);
}
