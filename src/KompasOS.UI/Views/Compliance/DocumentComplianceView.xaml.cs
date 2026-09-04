using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Compliance;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Compliance;

public partial class DocumentComplianceView : UserControl
{
    public DocumentComplianceView(DocumentComplianceViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
