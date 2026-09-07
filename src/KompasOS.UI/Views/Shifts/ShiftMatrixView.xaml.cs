using System.Windows.Controls;
using KompasOS.UI.ViewModels.Shifts;

namespace KompasOS.UI.Views.Shifts;

public partial class ShiftMatrixView : UserControl
{
    public ShiftMatrixView(ShiftMatrixViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // Matris mağaza siyahısını və iş rejimlərini şəbəkədən oxuyur — konstruktor async
        // iş görə bilməz, ona görə yükləmə `Loaded`-dədir.
        Loaded += (_, _) =>
        {
            if (vm.LoadCommand.CanExecute(null)) vm.LoadCommand.Execute(null);
        };
    }
}
