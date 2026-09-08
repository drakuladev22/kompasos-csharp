using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Support;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Support;

public partial class InterBranchChatView : UserControl
{
    public InterBranchChatView(InterBranchChatViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
