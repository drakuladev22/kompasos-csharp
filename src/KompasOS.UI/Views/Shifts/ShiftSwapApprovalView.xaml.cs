using System.Windows.Controls;
using KompasOS.UI.ViewModels.Shifts;

namespace KompasOS.UI.Views.Shifts;

public partial class ShiftSwapApprovalView : UserControl
{
    public ShiftSwapApprovalView(ShiftSwapApprovalViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // Növbə şəbəkədən oxunur — konstruktor async iş görə bilməz.
        Loaded += (_, _) =>
        {
            if (vm.LoadCommand.CanExecute(null)) vm.LoadCommand.Execute(null);
        };
    }
}
