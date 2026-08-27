using System.Windows.Controls;
using KompasOS.UI.ViewModels;

namespace KompasOS.UI.Views.Kiosk;

public partial class KioskMainView : UserControl
{
    public KioskMainView(KioskViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }
}
