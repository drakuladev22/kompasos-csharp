using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.SalesReview;
using System.Windows.Controls;

namespace KompasOS.UI.Views.SalesReview;

public partial class SalesReviewQueueView : UserControl
{
    public SalesReviewQueueView(SalesReviewQueueViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
