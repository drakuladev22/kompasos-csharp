using System.Windows.Controls;
using KompasOS.UI.ViewModels.Developer;

namespace KompasOS.UI.Views.Developer;

public partial class DeveloperConsoleView : UserControl
{
    public DeveloperConsoleView(DeveloperConsoleViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        // Gizli `async void` YOX — `LoadAsync` tam guard-lıdır, başladırıq və gözləmirik.
        Loaded += (_, _) => _ = vm.LoadAsync();
    }
}
