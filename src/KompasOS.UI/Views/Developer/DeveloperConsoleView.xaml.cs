using System.Windows.Controls;
using KompasOS.UI.ViewModels.Developer;

namespace KompasOS.UI.Views.Developer;

public partial class DeveloperConsoleView : UserControl
{
    public DeveloperConsoleView(DeveloperConsoleViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
