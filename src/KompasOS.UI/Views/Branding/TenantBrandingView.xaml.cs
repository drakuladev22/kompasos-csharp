using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Branding;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Branding;

public partial class TenantBrandingView : UserControl
{
    public TenantBrandingView(TenantBrandingViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
