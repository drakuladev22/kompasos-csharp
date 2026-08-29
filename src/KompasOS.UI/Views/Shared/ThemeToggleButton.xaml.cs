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
/// qurur — MainWindow.xaml sadəcə <c>&lt;shared:ThemeToggleButton /&gt;</c>
/// yazır, VM/ikon/tooltip idarəsi burada gizlənir.
/// </summary>
public partial class ThemeToggleButton : UserControl
{
    public ThemeToggleButton()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not null) return;
        if (Application.Current is not App app) return;
        var svc = app.Services.GetService<IThemeService>();
        if (svc is null) return;
        DataContext = new ThemeToggleViewModel(svc);
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is ThemeToggleViewModel vm)
        {
            try { vm.CycleNext(); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[ThemeToggle] {ex}"); }
        }
    }
}
