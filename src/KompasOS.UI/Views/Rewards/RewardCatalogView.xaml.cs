using System.Windows.Controls;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Rewards;

namespace KompasOS.UI.Views.Rewards;

public partial class RewardCatalogView : UserControl
{
    public RewardCatalogView(RewardCatalogViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
