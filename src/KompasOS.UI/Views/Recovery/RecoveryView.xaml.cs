using System.Windows.Controls;
using KompasOS.UI.ViewModels;

namespace KompasOS.UI.Views.Recovery;

public partial class RecoveryView : UserControl
{
    public RecoveryView(RecoveryViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // Panelin açıq olub-olmayacağı MÖVCUD vəziyyətdən asılıdır (config var/yox, bağlantı
        // işləyir/işləmir) və bunu öyrənmək üçün şəbəkəyə çıxmaq lazımdır — konstruktor isə
        // async iş görə bilməz. Ona görə qərar `Loaded`-də verilir.
        Loaded += (_, _) =>
        {
            if (vm.InitializeCommand.CanExecute(null)) vm.InitializeCommand.Execute(null);
        };
    }
}
