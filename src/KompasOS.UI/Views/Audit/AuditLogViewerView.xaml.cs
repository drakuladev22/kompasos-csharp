using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Audit;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Audit;

public partial class AuditLogViewerView : UserControl
{
    public AuditLogViewerView(AuditLogViewerViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
