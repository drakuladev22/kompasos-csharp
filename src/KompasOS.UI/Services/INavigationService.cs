using System;
using System.Windows.Controls;

namespace KompasOS.UI.Services;

/// <summary>
/// SPEC Faza 4 — ekranlar arasında keçidi idarə edir.
/// MainWindow-un mərkəzində bir <c>ContentControl</c> saxlanır və View-lər DI-dən çıxarılıb qoyulur.
/// Real ekran ağacı CSHARP-4-dən başlayaraq təyin olunur; bu skeletdir.
/// </summary>
public interface INavigationService
{
    UserControl? CurrentView { get; }
    event EventHandler? Navigated;

    void NavigateTo<TView>() where TView : UserControl;
}
