using System.Windows.Controls;
using KompasOS.UI.ViewModels.Dashboard;

namespace KompasOS.UI.Views.Dashboard;

public partial class DashboardBuilderView : UserControl
{
    private readonly DashboardBuilderViewModel _vm;

    public DashboardBuilderView(DashboardBuilderViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
        Unloaded += (_, _) => vm.Dispose();
    }
}
