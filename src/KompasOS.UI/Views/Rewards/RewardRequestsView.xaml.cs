using System.Windows.Controls;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Rewards;

namespace KompasOS.UI.Views.Rewards;

public partial class RewardRequestsView : UserControl
{
    public RewardRequestsView(RewardRequestsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
