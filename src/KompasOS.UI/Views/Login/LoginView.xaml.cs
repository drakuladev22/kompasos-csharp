using System.Windows.Controls;
using KompasOS.UI.ViewModels;

namespace KompasOS.UI.Views.Login;

public partial class LoginView : UserControl
{
    public LoginView(LoginViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.InitializeAsync();
    }
}
