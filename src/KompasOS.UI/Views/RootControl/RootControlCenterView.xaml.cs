using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using System.Windows.Controls;

namespace KompasOS.UI.Views.RootControl;

public partial class RootControlCenterView : UserControl
{
    public RootControlCenterView(RootControlViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
