using System;
using System.Windows.Controls;

namespace KompasOS.UI.Services;

/// <summary>
/// SPEC Faza 4 — ekranlar arasında keçidi idarə edir.
/// İki üsul: (a) tip-ilə (compile-time güvən), (b) route ilə (XAML-den çağrı üçün rahat).
/// </summary>
public interface INavigationService
{
    UserControl? CurrentView { get; }
    string? CurrentRoute { get; }
    event EventHandler? Navigated;

    void NavigateTo<TView>() where TView : UserControl;
    void NavigateTo(string route);
}
