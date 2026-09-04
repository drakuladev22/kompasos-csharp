using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Digest;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Digest;

public partial class ExecutiveDigestConfigView : UserControl
{
    public ExecutiveDigestConfigView(ExecutiveDigestConfigViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
