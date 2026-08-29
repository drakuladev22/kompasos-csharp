using System.Windows;
using KompasOS.UI.ViewModels.Master;

namespace KompasOS.UI.Views.Master;

/// <summary>
/// Modal 4-addımlı kill-switch sihirbaz pəncərəsi. Owner Master Panel host pəncərəsi olmalıdır ki,
/// wizard onun üstündə modal görünsün — sükutla açılmasın.
/// </summary>
public partial class KillSwitchOrderWizardWindow : Window
{
    public KillSwitchOrderWizardWindow(KillSwitchOrderWizardViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadTenantsAsync();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
