using System.Windows.Controls;
using KompasOS.UI.ViewModels.DbSwitch;

namespace KompasOS.UI.Views.DbSwitch;

public partial class DbSwitchView : UserControl
{
    public DbSwitchView(DbSwitchViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
