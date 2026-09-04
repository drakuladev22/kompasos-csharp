using System.Windows;

namespace KompasOS.UI.Services;

/// <summary>
/// Modal Window-lar üçün təhlükəsiz owner set-i. WPF-də `Window.Owner=this` və ya
/// `Owner=MainWindow` (bu window MainWindow-un özü olduqda) `InvalidOperationException`
/// verir. Bütün modal-lar (`ReasonInputWindow`, `NewEmployeeWindow`, `FlagGridWindow`,
/// və s.) bu helper-i istifadə etməlidir.
/// </summary>
public static class WindowOwnerHelper
{
    /// <summary>
    /// `win.Owner`-i aktiv MainWindow-a set edir; MainWindow yoxdursa və ya win
    /// özü MainWindow-durssa owner-siz açır.
    /// </summary>
    public static void SetOwnerToMainWindow(Window win)
    {
        var owner = Application.Current?.MainWindow;
        if (owner is not null && !ReferenceEquals(owner, win))
            win.Owner = owner;
    }
}
