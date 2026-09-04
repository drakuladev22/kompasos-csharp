using System;
using System.Windows;
using System.Windows.Controls;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// Titlebar-a yerləşən tema keçidi düyməsi. DI-dan
/// <see cref="IThemeService"/> alıb kiçik <see cref="ThemeToggleViewModel"/>
/// qurur — view-lar sadəcə <c>&lt;shared:ThemeToggleButton /&gt;</c>
/// yazır, VM/ikon/tooltip idarəsi burada gizlənir.
/// </summary>
public partial class ThemeToggleButton : UserControl
{
    private ThemeToggleViewModel? _vm;

    public ThemeToggleButton()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // BUG FIX: əvvəl `if (DataContext is not null) return;` yazılmışdı — UserControl-un
        // DataContext-i valideyn view-dan (LoginViewModel və s.) INHERIT olunduğu üçün bu şərt
        // həmişə doğru çıxır, VM heç vaxt qurulmurdu və `{Binding IconKind}` boş düymə verirdi.
        // İndi VM birbaşa daxili Button-a verilir — valideyn DataContext-i ilə toqquşmur.
        if (_vm is not null) return;
        if (Application.Current is not App app) return;

        var svc = app.Services.GetService<IThemeService>();
        if (svc is null) return;

        _vm = new ThemeToggleViewModel(svc);
        RootButton.DataContext = _vm;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // Memory leak fix: ThemeService singleton-dur; VM ona event abunəsi saxlayır.
        // Abunə kəsilməsə hər view yükləməsində bir VM əbədi yaşayır.
        _vm?.Dispose();
        _vm = null;
        RootButton.DataContext = null;
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        try { _vm?.CycleNext(); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[ThemeToggle] {ex}"); }
    }
}
