using System.Windows.Controls;
using KompasOS.UI.ViewModels.Positions;

namespace KompasOS.UI.Views.Positions;

public partial class PositionManagementView : UserControl
{
    public PositionManagementView(PositionManagementViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
