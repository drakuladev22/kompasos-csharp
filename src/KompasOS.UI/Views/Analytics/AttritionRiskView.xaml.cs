using System.Windows.Controls;
using KompasOS.UI.ViewModels.Analytics;

namespace KompasOS.UI.Views.Analytics;

public partial class AttritionRiskView : UserControl
{
    public AttritionRiskView(AttritionRiskViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // Ballar şəbəkədən oxunur — konstruktor async iş görə bilməz.
        Loaded += (_, _) =>
        {
            if (vm.LoadCommand.CanExecute(null)) vm.LoadCommand.Execute(null);
        };
    }
}
