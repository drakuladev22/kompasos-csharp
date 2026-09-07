using System.Windows.Controls;
using KompasOS.UI.ViewModels.Devices;

namespace KompasOS.UI.Views.Devices;

public partial class DeviceManagementView : UserControl
{
    public DeviceManagementView(DeviceManagementViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // Siyahı şəbəkədən oxunur — konstruktor async iş görə bilməz, ona görə yükləmə
        // `Loaded`-dədir.
        Loaded += (_, _) =>
        {
            if (vm.LoadCommand.CanExecute(null)) vm.LoadCommand.Execute(null);
        };
    }
}
