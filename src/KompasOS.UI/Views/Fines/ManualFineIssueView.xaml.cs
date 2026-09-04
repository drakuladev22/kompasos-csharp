using System.Windows.Controls;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Fines;

namespace KompasOS.UI.Views.Fines;

/// <summary>
/// FAZA 6 / Y-31 — Kamera Operatorunun manual cərimə ekranı.
/// Yükləmə <c>LoadWhenAttached</c> ilədir (Y-65): birbaşa <c>Loaded += async</c> gizli
/// <c>async void</c> yaradır və tutulmamış istisna prosesi öldürür.
/// </summary>
public partial class ManualFineIssueView : UserControl
{
    public ManualFineIssueView(ManualFineIssueViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
