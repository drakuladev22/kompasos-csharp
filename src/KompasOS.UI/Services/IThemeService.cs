using System;
using KompasOS.Infrastructure.Preferences;

namespace KompasOS.UI.Services;

/// <summary>
/// Runtime tema keçidi: MergedDictionaries + MaterialDesign BaseTheme
/// eyni anda dəyişdirilir ki, tema keçidi zamanı yarımçıq görünüş olmasın.
/// </summary>
public interface IThemeService
{
    /// <summary>Hazırda tətbiq olunmuş effektiv rejim (System → Light/Dark-a həll olunmuş dəyər).</summary>
    ThemeMode Current { get; }

    /// <summary>İstifadəçinin seçdiyi rejim (System qala bilər).</summary>
    ThemeMode Selection { get; }

    /// <summary>Rejimi dəyişdirir, saxlayır və UI-a tətbiq edir.</summary>
    void Set(ThemeMode mode);

    /// <summary>Hazırda saxlanılmış rejimi UI-a tətbiq edir (start-up sinxronu üçün).</summary>
    void Apply();

    event EventHandler<ThemeMode>? ThemeChanged;
}
