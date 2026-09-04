using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Profile;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Profile;

public partial class EmployeeProfileView : UserControl
{
    public EmployeeProfileView(EmployeeProfileViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
