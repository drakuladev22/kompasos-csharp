using System.Windows.Controls;
using KompasOS.UI.ViewModels.Backup;

namespace KompasOS.UI.Views.Backup;

public partial class BackupAccessView : UserControl
{
    public BackupAccessView(BackupAccessViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
