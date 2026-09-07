using System.Windows.Controls;
using KompasOS.UI.ViewModels.Performance;

namespace KompasOS.UI.Views.Performance;

public partial class PerformanceReviewView : UserControl
{
    public PerformanceReviewView(PerformanceReviewViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // Namizəd siyahısı və KPI kataloqu şəbəkədən oxunur.
        Loaded += (_, _) =>
        {
            if (vm.LoadCommand.CanExecute(null)) vm.LoadCommand.Execute(null);
        };
    }
}
