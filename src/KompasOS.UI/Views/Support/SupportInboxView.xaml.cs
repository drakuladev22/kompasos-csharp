using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Support;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Support;

public partial class SupportInboxView : UserControl
{
    public SupportInboxView(SupportInboxViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
