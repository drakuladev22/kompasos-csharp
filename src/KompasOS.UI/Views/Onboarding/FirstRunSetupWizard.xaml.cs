using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Onboarding;
using System.Windows.Controls;
using System.Windows;

namespace KompasOS.UI.Views.Onboarding;

public partial class FirstRunSetupWizard : UserControl
{
    private readonly FirstRunSetupWizardViewModel _vm;

    public FirstRunSetupWizard(FirstRunSetupWizardViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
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
