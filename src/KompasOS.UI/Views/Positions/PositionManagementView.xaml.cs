using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Positions;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Positions;

public partial class PositionManagementView : UserControl
{
    public PositionManagementView(PositionManagementViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
