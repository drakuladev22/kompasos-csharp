using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Fines;

public partial class FinesReviewView : UserControl
{
    public FinesReviewView(FinesReviewViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
