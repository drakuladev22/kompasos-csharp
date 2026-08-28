using System.Windows.Controls;
using KompasOS.UI.ViewModels.Erp;

namespace KompasOS.UI.Views.Erp;

public partial class ErpConnectionView : UserControl
{
    public ErpConnectionView(ErpConnectionViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
