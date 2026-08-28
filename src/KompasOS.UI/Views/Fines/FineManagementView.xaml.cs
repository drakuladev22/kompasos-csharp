using System.Windows.Controls;
using KompasOS.UI.ViewModels.Fines;

namespace KompasOS.UI.Views.Fines;

public partial class FineManagementView : UserControl
{
    public FineManagementView(FineManagementViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
