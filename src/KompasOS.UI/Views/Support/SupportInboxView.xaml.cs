using System.Windows.Controls;
using KompasOS.UI.ViewModels.Support;

namespace KompasOS.UI.Views.Support;

public partial class SupportInboxView : UserControl
{
    public SupportInboxView(SupportInboxViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
