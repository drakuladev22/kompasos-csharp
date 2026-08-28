using System.Windows;
using System.Windows.Controls;
using KompasOS.UI.ViewModels.Onboarding;

namespace KompasOS.UI.Views.Onboarding;

public partial class FirstRunSetupWizard : UserControl
{
    private readonly FirstRunSetupWizardViewModel _vm;

    public FirstRunSetupWizard(FirstRunSetupWizardViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }

    private void ExecutivePasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox pb) _vm.ExecutivePassword = pb.Password;
    }

    private void InvitePasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox pb) _vm.InviteTemporaryPassword = pb.Password;
    }

    private void InvitePasswordBox_ClearAfterAdd(object sender, RoutedEventArgs e)
    {
        InvitePasswordBox.Clear();
    }
}
