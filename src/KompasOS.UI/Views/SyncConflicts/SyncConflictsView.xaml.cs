using System.Windows.Controls;
using KompasOS.UI.ViewModels.SyncConflicts;

namespace KompasOS.UI.Views.SyncConflicts;

public partial class SyncConflictsView : UserControl
{
    public SyncConflictsView(SyncConflictsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
