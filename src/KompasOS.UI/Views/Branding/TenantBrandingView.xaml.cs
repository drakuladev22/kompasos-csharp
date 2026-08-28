using System.Windows.Controls;
using KompasOS.UI.ViewModels.Branding;

namespace KompasOS.UI.Views.Branding;

public partial class TenantBrandingView : UserControl
{
    public TenantBrandingView(TenantBrandingViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
