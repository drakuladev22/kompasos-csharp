using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Backup;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Backup;

public partial class BackupAccessView : UserControl
{
    public BackupAccessView(BackupAccessViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
