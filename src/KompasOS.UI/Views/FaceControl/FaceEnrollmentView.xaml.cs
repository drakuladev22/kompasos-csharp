using System.Windows.Controls;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.FaceControl;

namespace KompasOS.UI.Views.FaceControl;

/// <summary>
/// FAZA 6 / Y-10 — üz qeydiyyatı idarəetmə ekranı.
/// <para>
/// Yükləmə <c>LoadWhenAttached</c> ilədir (Y-65): birbaşa <c>Loaded += async</c> gizli
/// <c>async void</c> yaradır və tutulmamış istisna prosesi öldürür.
/// </para>
/// </summary>
public partial class FaceEnrollmentView : UserControl
{
    public FaceEnrollmentView(FaceEnrollmentViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
