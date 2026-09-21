using System.Windows.Controls;
using KompasOS.UI.ViewModels.MyDay;
using KompasOS.UI.Views.Kiosk;

namespace KompasOS.UI.Views.MyDay;

/// <summary>
/// «Mənim günüm» ekranı — kiosk qabığının işçi tərəfi, adi proqramın içində.
///
/// <para>
/// <b>Kart şəbəkəsi TƏKRAR YAZILMIR:</b> <see cref="EmployeeHomeView"/> artıq 8 kartı
/// (cərimə, illik məzuniyyət, tapşırıq, xal, elan, açıq növbə, köçürmə, təhvil qeydi)
/// real məlumatla göstərir. İkinci nüsxə qursaydıq, biri dəyişəndə digəri sükutla
/// köhnələrdi. Ona görə həmin görüntü olduğu kimi bu ekranın içinə yerləşdirilir —
/// yeganə fərq onu KİMİN doldurmasıdır (kiosk PIN sessiyası yox, login sessiyası).
/// </para>
/// </summary>
public partial class MyDayView : UserControl
{
    public MyDayView(MyDayViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // Kartlar öz ViewModel-ini KONSTRUKTORDA alır, ona görə XAML-də yaradıla bilmir.
        CardsHost.Content = new EmployeeHomeView(vm.Home);

        // Şəbəkədən oxunur — konstruktor async iş görə bilməz.
        Loaded += (_, _) =>
        {
            if (vm.LoadCommand.CanExecute(null)) vm.LoadCommand.Execute(null);
        };
    }
}
