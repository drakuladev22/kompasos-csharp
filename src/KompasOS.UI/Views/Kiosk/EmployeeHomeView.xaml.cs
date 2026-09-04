using System.Windows.Controls;
using KompasOS.UI.ViewModels.Kiosk;

namespace KompasOS.UI.Views.Kiosk;

public partial class EmployeeHomeView : UserControl
{
    public EmployeeHomeView(EmployeeHomeViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }
}
