using System.Windows.Controls;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Leaves;

namespace KompasOS.UI.Views.Leaves;

/// <summary>
/// FAZA 6 / Y-28 — HR illik məzuniyyət təsdiq ekranı.
/// <para>
/// Yükləmə <c>LoadWhenAttached</c> ilədir (Y-65): birbaşa <c>Loaded += async</c> gizli
/// <c>async void</c> yaradır və tutulmamış istisna prosesi öldürür.
/// </para>
/// </summary>
public partial class AnnualLeaveApprovalsView : UserControl
{
    public AnnualLeaveApprovalsView(AnnualLeaveApprovalsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
