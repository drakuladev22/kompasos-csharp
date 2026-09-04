using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Benchmarks;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Benchmarks;

public partial class MultiStoreBenchmarkView : UserControl
{
    public MultiStoreBenchmarkView(MultiStoreBenchmarkViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
