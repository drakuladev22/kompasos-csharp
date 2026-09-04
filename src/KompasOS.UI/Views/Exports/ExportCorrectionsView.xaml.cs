using System.Windows.Controls;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Exports;

namespace KompasOS.UI.Views.Exports;

/// <summary>
/// FAZA 6 / Y-62 — export manual düzəlişləri ekranı.
/// <para>
/// Yükləmə <c>LoadWhenAttached</c> ilədir (Y-65): birbaşa <c>Loaded += async</c> gizli
/// <c>async void</c> yaradır və tutulmamış istisna prosesi öldürür.
/// </para>
/// </summary>
public partial class ExportCorrectionsView : UserControl
{
    public ExportCorrectionsView(ExportCorrectionsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
