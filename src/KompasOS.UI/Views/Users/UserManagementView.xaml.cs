using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Users;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Users;

public partial class UserManagementView : UserControl
{
    public UserManagementView(UserManagementViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
