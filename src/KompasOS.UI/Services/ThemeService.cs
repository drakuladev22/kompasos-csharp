using System;
using System.Windows;
using KompasOS.Infrastructure.Preferences;
using MaterialDesignThemes.Wpf;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace KompasOS.UI.Services;

/// <summary>
/// Runtime tema keçidi. Şəkil: App.xaml açılışda Dark palitrasını mərcek edir;
/// bu servis DI-dan resolve olunanda yalnız istifadəçinin seçimini oxuyur —
/// tətbiqetmə <see cref="Apply"/> çağırışı ilə (App.OnStartup içindən) baş verir.
/// UI thread-də çağırılmalıdır (Application.Current.Resources dispatcher-affine).
/// </summary>
public sealed class ThemeService : IThemeService
{
    private const string LightDictName = "KompasColors.Light.xaml";
    private const string DarkDictName = "KompasColors.Dark.xaml";
    private const string LightDictPath = "Themes/KompasColors.Light.xaml";
    private const string DarkDictPath = "Themes/KompasColors.Dark.xaml";

    private readonly IThemeSettingsStore _store;
    private readonly ILogger<ThemeService> _log;
    private ThemeMode _selection;
    private ThemeMode _current;

    public ThemeService(IThemeSettingsStore store, ILogger<ThemeService> log)
    {
        _store = store;
        _log = log;
        _selection = _store.Load();
        _current = Resolve(_selection);
    }

    public ThemeMode Current => _current;
    public ThemeMode Selection => _selection;

    public event EventHandler<ThemeMode>? ThemeChanged;

    public void Set(ThemeMode mode)
    {
        _log.LogInformation("THEME_SET requested={Mode} current={Cur} selection={Sel}", mode, _current, _selection);
        _selection = mode;
        try { _store.Save(mode); }
        catch (Exception ex) { _log.LogWarning(ex, "Tema seçimi saxlanıla bilmədi (davam edilir)."); }
        ApplyInternal(force: true); // Selection eyni olsa da Resolve dəyişə bilər (System → Light/Dark)
        _log.LogInformation("THEME_APPLIED new={Cur}", _current);
    }

    public void Apply() => ApplyInternal(force: true);

    private void ApplyInternal(bool force)
    {
        var target = Resolve(_selection);
        if (!force && target == _current) return;

        var app = Application.Current;
        if (app is null)
        {
            _log.LogDebug("Application.Current null — tema tətbiqi atlanır.");
            return;
        }

        if (app.Dispatcher is not null && !app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.Invoke(() => ApplyInternal(force));
            return;
        }

        SwapMergedDictionary(app, target);
        SwapMaterialDesignBaseTheme(target);

        _current = target;
        try { ThemeChanged?.Invoke(this, _current); }
        catch (Exception ex) { _log.LogWarning(ex, "ThemeChanged abunəçisi istisna atdı."); }
    }

    private static ThemeMode Resolve(ThemeMode selection)
    {
        if (selection != ThemeMode.System) return selection;
        return DetectSystemPreference();
    }

    private static ThemeMode DetectSystemPreference()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v)
            {
                return v == 0 ? ThemeMode.Dark : ThemeMode.Light;
            }
        }
        catch
        {
            // Registry əlçatan deyilsə → təhlükəsiz defolt.
        }
        return ThemeMode.Dark;
    }

    private void SwapMergedDictionary(Application app, ThemeMode target)
    {
        var dicts = app.Resources.MergedDictionaries;

        string keepName = target == ThemeMode.Light ? LightDictName : DarkDictName;
        string dropName = target == ThemeMode.Light ? DarkDictName : LightDictName;
        string addPath = target == ThemeMode.Light ? LightDictPath : DarkDictPath;

        int keepIndex = FindDictionary(dicts, keepName);
        int dropIndex = FindDictionary(dicts, dropName);

        if (keepIndex >= 0 && dropIndex < 0)
        {
            return;
        }

        if (keepIndex < 0)
        {
            var toAdd = new ResourceDictionary
            {
                Source = new Uri(
                    "pack://application:,,,/KompasOS.UI;component/" + addPath,
                    UriKind.Absolute)
            };
            if (dropIndex >= 0)
            {
                dicts[dropIndex] = toAdd;
                dropIndex = -1;
            }
            else
            {
                dicts.Add(toAdd);
            }
        }

        if (dropIndex >= 0)
        {
            dicts.RemoveAt(dropIndex);
        }
    }

    private static int FindDictionary(
        System.Collections.ObjectModel.Collection<ResourceDictionary> dicts,
        string endsWith)
    {
        for (int i = 0; i < dicts.Count; i++)
        {
            var src = dicts[i].Source;
            if (src is not null &&
                src.OriginalString.Replace('\\', '/').EndsWith(endsWith, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    private void SwapMaterialDesignBaseTheme(ThemeMode target)
    {
        try
        {
            var helper = new PaletteHelper();
            var theme = helper.GetTheme();
            var desired = target == ThemeMode.Light ? BaseTheme.Light : BaseTheme.Dark;
            theme.SetBaseTheme(desired);
            helper.SetTheme(theme);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "MaterialDesign BaseTheme dəyişdirilə bilmədi.");
        }
    }
}
