using System.Windows.Controls;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Employees;

namespace KompasOS.UI.Views.Employees;

/// <summary>
/// BACKLOG-1 — kamera nəzarətçisinə filial təyinatı ekranı.
/// <para>
/// Yükləmə <c>LoadWhenAttached</c> ilədir (Y-65): birbaşa <c>Loaded += async</c> gizli
/// <c>async void</c> yaradır və tutulmamış istisna prosesi öldürür.
/// </para>
/// </summary>
public partial class CameraOperatorStoresView : UserControl
{
    public CameraOperatorStoresView(CameraOperatorStoresViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
