using System.Windows.Controls;
using KompasOS.UI.ViewModels.Licensing;

namespace KompasOS.UI.Views.Licensing;

public partial class LicenseBlockedView : UserControl
{
    public LicenseBlockedView(LicenseBlockedViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }
}
