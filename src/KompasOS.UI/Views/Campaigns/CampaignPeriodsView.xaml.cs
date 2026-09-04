using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Campaigns;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Campaigns;

public partial class CampaignPeriodsView : UserControl
{
    public CampaignPeriodsView(CampaignPeriodsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
