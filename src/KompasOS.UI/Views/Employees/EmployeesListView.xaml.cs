using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Employees;

public partial class EmployeesListView : UserControl
{
    public EmployeesListView(EmployeesListViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
