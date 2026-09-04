using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Analytics;

public partial class AnalyticsView : UserControl
{
    public AnalyticsView(AnalyticsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
