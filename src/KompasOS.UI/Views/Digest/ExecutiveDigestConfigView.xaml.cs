using System.Windows.Controls;
using KompasOS.UI.ViewModels.Digest;

namespace KompasOS.UI.Views.Digest;

public partial class ExecutiveDigestConfigView : UserControl
{
    public ExecutiveDigestConfigView(ExecutiveDigestConfigViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
