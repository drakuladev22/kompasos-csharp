using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.SyncConflicts;
using System.Windows.Controls;

namespace KompasOS.UI.Views.SyncConflicts;

public partial class SyncConflictsView : UserControl
{
    public SyncConflictsView(SyncConflictsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
