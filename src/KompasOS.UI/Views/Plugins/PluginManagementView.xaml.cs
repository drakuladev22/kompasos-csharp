using System.Windows.Controls;
using KompasOS.UI.ViewModels.Plugins;

namespace KompasOS.UI.Views.Plugins;

public partial class PluginManagementView : UserControl
{
    public PluginManagementView(PluginManagementViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
