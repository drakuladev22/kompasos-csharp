using System.Windows.Controls;
using KompasOS.UI.ViewModels.Users;

namespace KompasOS.UI.Views.Users;

public partial class UserManagementView : UserControl
{
    public UserManagementView(UserManagementViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
