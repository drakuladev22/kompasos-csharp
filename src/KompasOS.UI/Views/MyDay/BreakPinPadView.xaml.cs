using System.Windows.Controls;

namespace KompasOS.UI.Views.MyDay;

/// <summary>
/// Fasilə ekranının PIN pad-i. <c>DataContext</c> sahibi pəncərədən gəlir
/// (<c>BreakLockViewModel.Pad</c>) — code-behind-da məntiq yoxdur.
/// </summary>
public partial class BreakPinPadView : UserControl
{
    public BreakPinPadView()
    {
        InitializeComponent();
    }
}
