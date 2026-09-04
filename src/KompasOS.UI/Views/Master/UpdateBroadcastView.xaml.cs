using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Master;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Master;

public partial class UpdateBroadcastView : UserControl
{
    public UpdateBroadcastView(UpdateBroadcastViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
