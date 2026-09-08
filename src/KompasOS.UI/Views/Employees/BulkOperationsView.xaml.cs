using System.Windows.Controls;
using KompasOS.UI.ViewModels.Employees;

namespace KompasOS.UI.Views.Employees;

public partial class BulkOperationsView : UserControl
{
    public BulkOperationsView(BulkOperationsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // Namizəd siyahısı şəbəkədən oxunur — konstruktor async iş görə bilməz.
        Loaded += (_, _) =>
        {
            if (vm.LoadCommand.CanExecute(null)) vm.LoadCommand.Execute(null);
        };
    }
}
