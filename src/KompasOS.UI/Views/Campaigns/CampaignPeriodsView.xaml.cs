using System.Windows.Controls;
using KompasOS.UI.ViewModels.Campaigns;

namespace KompasOS.UI.Views.Campaigns;

public partial class CampaignPeriodsView : UserControl
{
    public CampaignPeriodsView(CampaignPeriodsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
