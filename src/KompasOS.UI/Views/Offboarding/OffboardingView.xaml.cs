using System.Windows.Controls;
using KompasOS.UI.ViewModels.Offboarding;

namespace KompasOS.UI.Views.Offboarding;

public partial class OffboardingView : UserControl
{
    public OffboardingView(OffboardingViewModel vm)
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
