using System.Windows.Controls;
using KompasOS.UI.ViewModels;

namespace KompasOS.UI.Views.Recovery;

public partial class RecoveryView : UserControl
{
    public RecoveryView(RecoveryViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }
}
