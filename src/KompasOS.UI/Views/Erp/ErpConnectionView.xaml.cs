using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Erp;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Erp;

public partial class ErpConnectionView : UserControl
{
    public ErpConnectionView(ErpConnectionViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
