using System.Windows.Controls;
using KompasOS.UI.ViewModels.Documents;

namespace KompasOS.UI.Views.Documents;

public partial class EmployeeDocumentsView : UserControl
{
    public EmployeeDocumentsView(EmployeeDocumentsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
