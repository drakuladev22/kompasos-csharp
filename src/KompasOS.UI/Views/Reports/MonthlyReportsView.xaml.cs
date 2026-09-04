using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Reports;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Reports;

public partial class MonthlyReportsView : UserControl
{
    public MonthlyReportsView(MonthlyReportsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
