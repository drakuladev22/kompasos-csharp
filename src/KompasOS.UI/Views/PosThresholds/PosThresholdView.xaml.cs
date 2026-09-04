using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.PosThresholds;
using System.Windows.Controls;

namespace KompasOS.UI.Views.PosThresholds;

public partial class PosThresholdView : UserControl
{
    public PosThresholdView(PosThresholdViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
