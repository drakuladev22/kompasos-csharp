using System.Windows.Controls;
using KompasOS.UI.ViewModels.Overtime;

namespace KompasOS.UI.Views.Overtime;

public partial class OvertimeTrackingView : UserControl
{
    public OvertimeTrackingView(OvertimeTrackingViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
