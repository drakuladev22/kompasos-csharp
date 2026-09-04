using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Plugins;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Plugins;

public partial class PluginManagementView : UserControl
{
    public PluginManagementView(PluginManagementViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
