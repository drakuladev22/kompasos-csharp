using System.Windows.Controls;
using KompasOS.UI.ViewModels.Master;

namespace KompasOS.UI.Views.Master;

public partial class VendorTelemetryDashboardView : UserControl
{
    public VendorTelemetryDashboardView(VendorTelemetryDashboardViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
