using System.Windows.Controls;
using KompasOS.UI.ViewModels.Plugins;

namespace KompasOS.UI.Views.Plugins;

public partial class PluginInstallWizard : UserControl
{
    public PluginInstallWizard(PluginInstallWizardViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }
}
