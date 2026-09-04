using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using KompasOS.Infrastructure.Preferences;
using KompasOS.UI.Services;

namespace KompasOS.UI.ViewModels.Shared;

/// <summary>
/// Titlebar-dakı tema keçidi düyməsi üçün kiçik VM: ikon + tooltip cari
/// seçimə uyğun yenilənir, klik dövrü Light → Dark → System → Light.
/// </summary>
public sealed class ThemeToggleViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IThemeService _themeService;
    private readonly EventHandler<ThemeMode> _themeChangedHandler;
    private bool _disposed;

    public ThemeToggleViewModel(IThemeService themeService)
    {
        _themeService = themeService;
        // Memory leak fix: anonim lambda saxlanılmasa abunəni kəsmək mümkün olmur;
        // ThemeService singleton olduğu üçün hər VM əbədi yaşayırdı.
        _themeChangedHandler = (_, _) => RaiseAll();
        _themeService.ThemeChanged += _themeChangedHandler;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _themeService.ThemeChanged -= _themeChangedHandler;
    }

    public string IconKind => _themeService.Selection switch
    {
        ThemeMode.Light => "WeatherNight",       // seçim Light → basılınca Dark-a keçir
        ThemeMode.Dark => "ThemeLightDark",      // seçim Dark → basılınca System-ə keçir
        ThemeMode.System => "WeatherSunny",      // seçim System → basılınca Light-a qayıdır
        _ => "ThemeLightDark"
    };

    public string ToolTipText => _themeService.Selection switch
    {
        ThemeMode.Light => "Tema: Işıqlı (növbəti: Qaranlıq)",
        ThemeMode.Dark => "Tema: Qaranlıq (növbəti: Sistem)",
        ThemeMode.System => "Tema: Sistem (növbəti: Işıqlı)",
        _ => "Tema"
    };

    public void CycleNext()
    {
        var next = _themeService.Selection switch
        {
            ThemeMode.Light => ThemeMode.Dark,
            ThemeMode.Dark => ThemeMode.System,
            ThemeMode.System => ThemeMode.Light,
            _ => ThemeMode.Light
        };
        _themeService.Set(next);
        RaiseAll();
    }

    private void RaiseAll()
    {
        Raise(nameof(IconKind));
        Raise(nameof(ToolTipText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name!));
}
