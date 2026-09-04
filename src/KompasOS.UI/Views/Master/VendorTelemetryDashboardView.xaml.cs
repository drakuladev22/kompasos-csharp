using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Master;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Master;

public partial class VendorTelemetryDashboardView : UserControl
{
    public VendorTelemetryDashboardView(VendorTelemetryDashboardViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
