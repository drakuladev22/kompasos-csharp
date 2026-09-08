using System.Windows.Controls;
using KompasOS.UI.ViewModels.Exceptions;

namespace KompasOS.UI.Views.Exceptions;

public partial class ExceptionInboxView : UserControl
{
    public ExceptionInboxView(ExceptionInboxViewModel vm)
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
