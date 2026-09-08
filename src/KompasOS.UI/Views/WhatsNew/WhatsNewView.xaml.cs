using System.Windows.Controls;
using KompasOS.UI.ViewModels.WhatsNew;

namespace KompasOS.UI.Views.WhatsNew;

public partial class WhatsNewView : UserControl
{
    public WhatsNewView(WhatsNewViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // Jurnal şəbəkədən oxunur — konstruktor async iş görə bilməz.
        Loaded += (_, _) =>
        {
            if (vm.LoadCommand.CanExecute(null)) vm.LoadCommand.Execute(null);
        };
    }
}
