using System.Windows.Controls;
using KompasOS.UI.ViewModels.Master;

namespace KompasOS.UI.Views.Master;

public partial class UpdateBroadcastView : UserControl
{
    public UpdateBroadcastView(UpdateBroadcastViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
