using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Tasks;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Tasks;

public partial class TaskBoardView : UserControl
{
    public TaskBoardView(TaskBoardViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
