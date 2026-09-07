using System.Windows.Controls;
using KompasOS.UI.ViewModels.Security;

namespace KompasOS.UI.Views.Security;

public partial class BreakGlassView : UserControl
{
    public BreakGlassView(BreakGlassViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // Siyahı şəbəkədən oxunur — konstruktor async iş görə bilməz.
        Loaded += (_, _) =>
        {
            if (vm.LoadCommand.CanExecute(null)) vm.LoadCommand.Execute(null);
        };
    }
}
