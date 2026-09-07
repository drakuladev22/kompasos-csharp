using System.Windows.Controls;
using KompasOS.UI.ViewModels.FieldReports;

namespace KompasOS.UI.Views.FieldReports;

public partial class FieldReportView : UserControl
{
    public FieldReportView(FieldReportViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // Siyahı şəbəkədən oxunur — konstruktor async iş görə bilməz.
        Loaded += (_, _) =>
        {
            if (vm.LoadCommand.CanExecute(null)) vm.LoadCommand.Execute(null);
        };
    }
}
