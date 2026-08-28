using System.Windows.Controls;
using KompasOS.UI.ViewModels;

namespace KompasOS.UI.Views.Employees;

public partial class EmployeesListView : UserControl
{
    public EmployeesListView(EmployeesListViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
