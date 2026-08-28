using System.Windows.Controls;
using KompasOS.UI.ViewModels.PosThresholds;

namespace KompasOS.UI.Views.PosThresholds;

public partial class PosThresholdView : UserControl
{
    public PosThresholdView(PosThresholdViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
