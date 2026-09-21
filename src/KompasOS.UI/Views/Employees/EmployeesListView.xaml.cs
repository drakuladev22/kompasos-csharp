using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Employees;

public partial class EmployeesListView : UserControl
{
    private readonly EmployeesListViewModel _vm;

    /// <param name="profile">
    /// Sağ detal panelinin məzmunu — «İşçi Profili» ekranının EYNİ görünüş modeli.
    ///
    /// <para>
    /// <b>Niyə ekranın konstruktorunda, siyahı VM-inin içində yox:</b> profil VM-i dörd
    /// ayrı porta (repozitoriya, server saatı, hadisə dispetçeri, audit) bağlıdır. Onu
    /// siyahı VM-inə köçürsəydik, profillə ümumiyyətlə işi olmayan hər siyahı testi həmin
    /// portların saxta nüsxələrini qurmalı olardı. Hansı VM-in hansı paneli doldurması isə
    /// biznes qərarı deyil — ekran kompozisiyasıdır və code-behind-ın öz işidir
    /// (eyni naxış: <c>DataContext = vm</c>).
    /// </para>
    /// </param>
    public EmployeesListView(
        EmployeesListViewModel vm,
        KompasOS.UI.ViewModels.Profile.EmployeeProfileViewModel profile)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        ProfilePaneHost.DataContext = profile;

        // Seçilmiş sətir → panelin məzmunu. Adi `INotifyPropertyChanged` abunəsidir,
        // ayrıca hadisə tipi yaratmağa dəyməz.
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(EmployeesListViewModel.SelectedEmployee)) return;
            if (vm.SelectedEmployee is { } row) profile.ShowEmployee(row.Employee.Id, row.FullName);
        };

        this.LoadWhenAttached(() => vm.LoadAsync());
    }

    /// <summary>
    /// Esc sağ detal panelini bağlayır.
    ///
    /// <para>
    /// Panel modal deyil — bağlama düyməsi onsuz da var. Esc əlavə yoldur, çünki
    /// istifadəçi siyahıda klaviatura ilə gəzir və paneli bağlamaq üçün siçana keçmək
    /// ritmi pozur. Panel qapalı olanda hadisə <c>Handled</c> işarələnmir ki, Esc
    /// yuxarıdakı işləyicilərə (məs. dialoq) çatsın.
    /// </para>
    /// </summary>
    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape && _vm.IsProfilePaneOpen)
        {
            _vm.CloseProfilePaneCommand.Execute(null);
            e.Handled = true;
        }

        base.OnPreviewKeyDown(e);
    }
}
