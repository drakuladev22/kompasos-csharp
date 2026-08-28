using System.Windows.Controls;
using KompasOS.UI.ViewModels.SalesReview;

namespace KompasOS.UI.Views.SalesReview;

public partial class SalesReviewQueueView : UserControl
{
    public SalesReviewQueueView(SalesReviewQueueViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
