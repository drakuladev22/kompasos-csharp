using System.Windows.Controls;
using KompasOS.UI.ViewModels.Employees;

namespace KompasOS.UI.Views.Employees;

public partial class TransferApprovalView : UserControl
{
    public TransferApprovalView(TransferApprovalViewModel vm)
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
