using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Webhooks;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Webhooks;

public partial class WebhookRegistryView : UserControl
{
    public WebhookRegistryView(WebhookRegistryViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
