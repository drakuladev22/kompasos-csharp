using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Documents;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Documents;

public partial class EmployeeDocumentsView : UserControl
{
    public EmployeeDocumentsView(EmployeeDocumentsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
