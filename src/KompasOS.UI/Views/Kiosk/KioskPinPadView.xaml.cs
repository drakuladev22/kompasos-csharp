using System.Windows.Controls;
using KompasOS.UI.ViewModels.Kiosk;

namespace KompasOS.UI.Views.Kiosk;

public partial class KioskPinPadView : UserControl
{
    public KioskPinPadView(KioskPinPadViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }
}
