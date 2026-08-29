using System.Windows.Controls;
using KompasOS.UI.ViewModels.Benchmarks;

namespace KompasOS.UI.Views.Benchmarks;

public partial class MultiStoreBenchmarkView : UserControl
{
    public MultiStoreBenchmarkView(MultiStoreBenchmarkViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
