using System;
using System.Windows;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Employees;

namespace KompasOS.UI.Views.Employees;

/// <summary>
/// «Yeni işçi» modalı — QABIQ. Validasiya, hash-lama, xəta mətni və porta çağırış
/// <see cref="EmployeeEditViewModel"/>-dədir; burada yalnız WPF-ə xas iki şey qalır:
/// <c>PasswordBox</c>-ların oxunması və dialoq nəticəsinin verilməsi.
/// </summary>
public partial class EmployeeEditWindow : Window
{
    private readonly EmployeeEditViewModel _vm;

    public EmployeeEditWindow(EmployeeEditViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;

        // `PasswordBox` bilərəkdən binding dəstəkləmir — dəyər YALNIZ «Yarat» anında oxunur.
        vm.PinProvider = () => PinBox.Password;
        vm.PasswordProvider = () => PasswordBoxControl.Password;
        vm.CloseRequested += OnCloseRequested;

        Loaded += OnLoaded;
        Closed += OnClosed;
        WindowOwnerHelper.SetOwnerToMainWindow(this);
    }

    /// <summary>Yaradılan işçinin tam adı; ləğv edilibsə <c>null</c>.</summary>
    public string? CreatedFullName => _vm.CreatedFullName;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Y-17 sinfi: `async void` handler-i HƏMİŞƏ tam əhatə olunmalıdır. «LoadAsync öz
        // istisnasını udur» — bu, ÇAĞIRILAN kodun bugünkü daxili qurluşuna güvənməkdir;
        // orada bir gün guard-dan kənar sətir yaransa, istisna birbaşa
        // `DispatcherUnhandledException`-a çıxıb prosesi öldürərdi.
        try { await _vm.LoadAsync(); }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[EmployeeEditWindow.OnLoaded] {ex}");
        }
    }

    private void OnCloseRequested(object? sender, bool created)
    {
        DialogResult = created;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        // Abunəlik qalarsa pəncərə GC-yə düşməz (VM transient olsa da hadisə iki tərəfli tutur).
        _vm.CloseRequested -= OnCloseRequested;
        _vm.PinProvider = () => string.Empty;
        _vm.PasswordProvider = () => string.Empty;
    }

    /// <summary>Fon qatına klik = ləğv (qalan modal pəncərələrlə eyni davranış).</summary>
    private void Scrim_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        => DialogResult = false;

    /// <summary>
    /// `PasswordBox` binding etmədiyinə görə «Yarat» düyməsinin vəziyyəti dəyişməlidirsə
    /// komanda yenidən qiymətləndirilir; həmçinin köhnə xəta mətni yazarkən silinir.
    /// </summary>
    private void Credential_Changed(object sender, RoutedEventArgs e)
    {
        _vm.ErrorMessage = null;
    }
}
