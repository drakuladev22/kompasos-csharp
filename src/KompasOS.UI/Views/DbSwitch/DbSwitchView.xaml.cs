using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.DbSwitch;
using System.Windows.Controls;

namespace KompasOS.UI.Views.DbSwitch;

public partial class DbSwitchView : UserControl
{
    public DbSwitchView(DbSwitchViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
