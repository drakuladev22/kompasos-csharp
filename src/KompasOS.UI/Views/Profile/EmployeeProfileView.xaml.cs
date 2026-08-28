using System.Windows.Controls;
using KompasOS.UI.ViewModels.Profile;

namespace KompasOS.UI.Views.Profile;

public partial class EmployeeProfileView : UserControl
{
    public EmployeeProfileView(EmployeeProfileViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
