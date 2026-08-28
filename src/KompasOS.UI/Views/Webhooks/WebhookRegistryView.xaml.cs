using System.Windows.Controls;
using KompasOS.UI.ViewModels.Webhooks;

namespace KompasOS.UI.Views.Webhooks;

public partial class WebhookRegistryView : UserControl
{
    public WebhookRegistryView(WebhookRegistryViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
