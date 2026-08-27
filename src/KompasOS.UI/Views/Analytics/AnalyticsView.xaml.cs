using System.Windows.Controls;
using KompasOS.UI.ViewModels;

namespace KompasOS.UI.Views.Analytics;

public partial class AnalyticsView : UserControl
{
    public AnalyticsView(AnalyticsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
