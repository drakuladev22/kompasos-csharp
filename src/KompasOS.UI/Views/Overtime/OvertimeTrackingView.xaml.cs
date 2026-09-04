using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Overtime;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Overtime;

public partial class OvertimeTrackingView : UserControl
{
    public OvertimeTrackingView(OvertimeTrackingViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
