using System.Windows.Controls;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Leaves;

namespace KompasOS.UI.Views.Leaves;

/// <summary>
/// FAZA 6 — rəsmi bayram təqvimi ekranı.
/// <para>
/// Yükləmə <c>LoadWhenAttached</c> ilədir (Y-65): birbaşa <c>Loaded += async</c> gizli
/// <c>async void</c> yaradır və tutulmamış istisna prosesi öldürür.
/// </para>
/// </summary>
public partial class HolidayCalendarView : UserControl
{
    public HolidayCalendarView(HolidayCalendarViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
