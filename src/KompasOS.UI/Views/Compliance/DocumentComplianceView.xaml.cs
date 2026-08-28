using System.Windows.Controls;
using KompasOS.UI.ViewModels.Compliance;

namespace KompasOS.UI.Views.Compliance;

public partial class DocumentComplianceView : UserControl
{
    public DocumentComplianceView(DocumentComplianceViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
