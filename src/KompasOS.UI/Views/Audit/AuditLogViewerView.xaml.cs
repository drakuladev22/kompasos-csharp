using System.Windows.Controls;
using KompasOS.UI.ViewModels.Audit;

namespace KompasOS.UI.Views.Audit;

public partial class AuditLogViewerView : UserControl
{
    public AuditLogViewerView(AuditLogViewerViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
