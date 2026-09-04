using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Tasks;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Tasks;

public partial class TaskReviewView : UserControl
{
    public TaskReviewView(TaskReviewViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
