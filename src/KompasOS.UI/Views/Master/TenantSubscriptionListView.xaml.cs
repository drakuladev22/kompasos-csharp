using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Master;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Master;

public partial class TenantSubscriptionListView : UserControl
{
    public TenantSubscriptionListView(TenantSubscriptionListViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
