using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Dashboard;
using System.Windows.Controls;
using System.Windows;

namespace KompasOS.UI.Views.Dashboard;

public partial class DashboardBuilderView : UserControl
{
    private readonly DashboardBuilderViewModel _vm;

    public DashboardBuilderView(DashboardBuilderViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
        Unloaded += (_, _) => vm.Dispose();
    }

    private void CloseAddCardModal_Click(object sender, RoutedEventArgs e)
        => AddCardToggle.IsChecked = false;
}
