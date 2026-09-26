using System;
using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services.Employees;
using Microsoft.Extensions.Logging;
using KompasOS.UI.Services;

namespace KompasOS.UI.ViewModels.Employees;

/// <summary>
/// «Yeni işçi» modal formasının bütün məntiqi.
///
/// <para>
/// <b>Niyə code-behind-da deyil:</b> əvvəlki forma (<c>Views/Users/NewEmployeeWindow</c>)
/// validasiyanı da, hash-lamanı da, xəta göstərməsini də <c>Window</c>-un içində saxlayırdı —
/// yəni HEÇ BİRİ testdən keçmirdi. Burada pəncərə yalnız qabıqdır; aşağıdakı hər qərar
/// WPF-siz sınanır.
/// </para>
///
/// <para>
/// <b>Validasiya sərhədi:</b> buradakı yoxlamalar domen invariantlarının GÖRÜNTÜSÜDÜR
/// (istifadəçi «Yarat»a basmadan səbəbi görsün deyə). Həqiqi qərar
/// <see cref="UserManagementUseCase.CreateEmployeeAsync"/>, <see cref="Employee"/>
/// invariantları və DB check-ləridir; onlardan gələn mətn olduğu kimi göstərilir.
/// </para>
///
/// <para>
/// <b>Açıq mətn PAROL/PIN:</b> ViewModel-də <see cref="ObservablePropertyAttribute"/>
/// sahəsi kimi SAXLANMIR (binding → property → potensial trace/log). Pəncərə onları
/// <see cref="PinProvider"/>/<see cref="PasswordProvider"/> ilə yalnız «Yarat» anında
/// verir; dərhal hash-lanır və porta YALNIZ hash keçir. Heç bir status/xəta mətninə,
/// heç bir log sətrinə düşmür.
/// </para>
/// </summary>
public partial class EmployeeEditViewModel : ObservableObject
{
    private static readonly Regex EmailRegex =
        new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled);
    private static readonly Regex DigitsOnlyRegex =
        new(@"^\d+$", RegexOptions.Compiled);

    private readonly IEmployeeFormPort _port;
    private readonly IPinHasher _hasher;
    private readonly ILogger<EmployeeEditViewModel> _log;

    public ObservableCollection<PositionOption> Positions { get; } = new();
    public ObservableCollection<StoreOption> Stores { get; } = new();
    public ObservableCollection<EmployeeOption> Referrers { get; } = new();

    [ObservableProperty] private string _firstName = string.Empty;
    [ObservableProperty] private string _lastName = string.Empty;
    [ObservableProperty] private string _username = string.Empty;
    [ObservableProperty] private string _notificationEmail = string.Empty;
    [ObservableProperty] private PositionOption? _selectedPosition;
    [ObservableProperty] private StoreOption? _selectedStore;
    [ObservableProperty] private EmployeeOption? _selectedReferrer;
    [ObservableProperty] private DateTime? _hireDate = DateTime.Today;
    [ObservableProperty] private DateTime? _dateOfBirth;
    [ObservableProperty] private DateTime? _scheduledDeactivationDate;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _isCatalogReady;

    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>Filial siyahısı gəlmədiyində göstərilən izah (yaratmağa MANE OLMUR).</summary>
    [ObservableProperty] private string? _storeNotice;

    /// <summary>Yaradılan işçinin tam adı — dialoq bağlananda çağırana qaytarılır.</summary>
    public string? CreatedFullName { get; private set; }

    /// <summary>
    /// Pəncərənin <c>PasswordBox</c>-larına körpü. <c>PasswordBox</c> bilərəkdən
    /// data-binding dəstəkləmir (mətn idarə olunan <c>string</c> kimi yaddaşda qalardı) —
    /// dəyər yalnız «Yarat» anında oxunur.
    /// </summary>
    public Func<string> PinProvider { get; set; } = () => string.Empty;
    public Func<string> PasswordProvider { get; set; } = () => string.Empty;

    /// <summary>Dialoqun bağlanma tələbi — <c>true</c> = işçi yaradıldı.</summary>
    public event EventHandler<bool>? CloseRequested;

    /// <summary>Canlı PIN siyasəti — yükləmədə oxunur, oxunmasa fallback qalır.</summary>
    private PinPolicy _pinPolicy = PinPolicy.Default;

    /// <summary>PIN sahəsinin ipucu — CANLI siyasətdən (əvvəl XAML-də sabit «4–8» idi).</summary>
    [ObservableProperty] private string _pinHint = DescribePin(PinPolicy.Default);

    /// <summary>PIN sahəsinin maksimal uzunluğu — canlı siyasətdən.</summary>
    [ObservableProperty] private int _pinMaxLength = PinPolicy.Default.MaxPinLength;

    internal static string DescribePin(PinPolicy p) =>
        p.MinPinLength == p.MaxPinLength
            ? $"Kiosk PIN-i ({p.MinPinLength} rəqəm)"
            : $"Kiosk PIN-i ({p.MinPinLength}–{p.MaxPinLength} rəqəm)";

    private async Task LoadPinPolicyAsync()
    {
        try
        {
            _pinPolicy = await _port.GetPinPolicyAsync();
        }
        catch (Exception ex)
        {
            // Siyasət oxunmasa forma bloklanmır — domen onsuz da canlı siyasəti tətbiq edir.
            _log.LogWarning(ex, "PIN_POLICY_LOAD_FAILED");
            _pinPolicy = PinPolicy.Default;
        }
        PinHint = DescribePin(_pinPolicy);
        PinMaxLength = _pinPolicy.MaxPinLength;
    }

    public EmployeeEditViewModel(
        IEmployeeFormPort port,
        IPinHasher hasher,
        ILogger<EmployeeEditViewModel> log)
    {
        _port = port;
        _hasher = hasher;
        _log = log;
    }

    /// <summary>
    /// Siyahıları yükləyir. Vəzifə siyahısı MƏCBURİDİR (onsuz draft qurula bilməz);
    /// filial və dəvət edən siyahıları opsionaldır və uğursuzluqları formanı bloklamır.
    /// </summary>
    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Kataloqlar yüklənir…";

            await LoadPinPolicyAsync();

            var positions = await _port.ListAssignablePositionsAsync();
            Positions.Clear();
            foreach (var p in positions) Positions.Add(p);

            if (Positions.Count == 0)
            {
                IsCatalogReady = false;
                ErrorMessage =
                    "Təyin edə biləcəyiniz vəzifə yoxdur — yalnız özünüzdən aşağı pilləli " +
                    "vəzifəyə işçi yarada bilərsiniz.";
                StatusMessage = null;
                return;
            }

            SelectedPosition ??= Positions[0];
            IsCatalogReady = true;
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            IsCatalogReady = false;
            _log.LogWarning(ex, "Vəzifə kataloqu yüklənmədi");
            ErrorMessage = "Vəzifə siyahısı yüklənmədi: " + Explain(ex);
            StatusMessage = null;
            return;
        }
        finally { IsBusy = false; }

        // Opsional siyahılar: biri sınsa da forma işlək qalır.
        await LoadStoresAsync();
        await LoadReferrersAsync();
        StatusMessage = null;
    }

    private async Task LoadStoresAsync()
    {
        try
        {
            var stores = await _port.ListStoresAsync();
            Stores.Clear();
            foreach (var s in stores) Stores.Add(s);
            StoreNotice = Stores.Count == 0
                ? "Aktiv filial tapılmadı — mağaza sonradan təyin edilə bilər."
                : null;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Filial siyahısı yüklənmədi");
            // Mağaza OPSİONAL sahədir — səbəbi de, amma yaratmağı bloklama.
            StoreNotice = "Filial siyahısı yüklənmədi: " + Explain(ex);
        }
    }

    private async Task LoadReferrersAsync()
    {
        try
        {
            var referrers = await _port.ListReferrersAsync();
            Referrers.Clear();
            foreach (var r in referrers) Referrers.Add(r);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Dəvət edən siyahısı yüklənmədi");
        }
    }

    /// <summary>
    /// Formanın domen invariantlarına uyğunluğunun GÖRÜNTÜSÜ. Qaytarılan mətn istifadəçiyə
    /// birbaşa göstərilir; <c>null</c> = göstəriləcək problem yoxdur.
    /// </summary>
    public string? Validate()
    {
        if (FirstName.Trim().Length < 2 || LastName.Trim().Length < 2)
            return "Ad və soyad ən azı 2 simvol olmalıdır.";

        if (SelectedPosition is null)
            return "Vəzifə seçilməlidir.";

        var email = NotificationEmail.Trim();
        if (email.Length > 0 && !EmailRegex.IsMatch(email))
            return "E-poçt formatı yanlışdır (məsələn ad@sirket.az).";

        var pin = PinProvider() ?? string.Empty;
        var password = PasswordProvider() ?? string.Empty;
        var username = Username.Trim();

        if (pin.Length > 0)
        {
            var policy = _pinPolicy;
            if (!DigitsOnlyRegex.IsMatch(pin)
                || pin.Length < policy.MinPinLength
                || pin.Length > policy.MaxPinLength)
                return $"PIN yalnız rəqəmlərdən ibarət olmalıdır " +
                       $"({policy.MinPinLength}–{policy.MaxPinLength} rəqəm).";
        }

        if (password.Length > 0)
        {
            var problems = PasswordPolicy.Default.Validate(password);
            if (problems.Count > 0)
                return PasswordPolicy.Describe(problems);
            if (username.Length == 0)
                return "Şifrə ilə giriş üçün istifadəçi adı da tələb olunur.";
        }

        if (username.Length > 0 && password.Length == 0 && pin.Length == 0)
            return "İstifadəçi adı verilib, lakin şifrə boşdur — ya şifrə təyin edin, ya da PIN verin.";

        // Employee.AssertHasAuthenticationMethod-un eyni şərti (DB: chk_employee_auth).
        if (pin.Length == 0 && (username.Length == 0 || password.Length == 0))
            return "İşçinin ən azı bir autentifikasiya vasitəsi olmalıdır " +
                   "(PIN, və ya istifadəçi adı + şifrə).";

        return null;
    }

    private bool CanSave() => !IsBusy && IsCatalogReady;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (IsBusy) return;

        var problem = Validate();
        if (problem is not null)
        {
            ErrorMessage = problem;
            return;
        }

        try
        {
            IsBusy = true;
            ErrorMessage = null;
            StatusMessage = "Yaradılır…";

            var pin = PinProvider() ?? string.Empty;
            var password = PasswordProvider() ?? string.Empty;

            // Auth #1 dərsi: Hash sinxron config oxumur — pepper əvvəlcədən yüklənir
            // (idempotent), əks halda sinxron metod içində sync-over-async donma olurdu.
            await _hasher.PreloadAsync();
            var pinHash = pin.Length == 0 ? null : _hasher.Hash(pin);
            var passwordHash = password.Length == 0 ? null : _hasher.Hash(password);

            var draft = new EmployeeDraft(
                EmployeeId: Guid.NewGuid(),
                Position: SelectedPosition!.Position,
                Name: new EmployeeName(FirstName.Trim(), LastName.Trim()),
                StoreId: SelectedStore?.Id,
                Username: Blank(Username),
                NotificationEmail: Blank(NotificationEmail),
                HireDate: ToDateOnly(HireDate),
                DateOfBirth: ToDateOnly(DateOfBirth),
                ScheduledDeactivationDate: ToDateOnly(ScheduledDeactivationDate),
                ReferredByEmployeeId: SelectedReferrer?.Id);

            CreatedFullName = await _port.CreateEmployeeAsync(draft, passwordHash, pinHash);
            StatusMessage = null;
            CloseRequested?.Invoke(this, true);
        }
        catch (Exception ex)
        {
            // Loga YALNIZ istisna düşür — draft-da açıq mətn kredensial yoxdur.
            _log.LogWarning(ex, "Yeni işçi yaradıla bilmədi");
            ErrorMessage = Explain(ex);
            StatusMessage = null;
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void Cancel()
    {
        CreatedFullName = null;
        CloseRequested?.Invoke(this, false);
    }

    /// <summary>
    /// Domen rəddi istifadəçiyə OLDUĞU KİMİ çatır — həmin mətnlər Azərbaycan dilində
    /// yazılıb və məhz istifadəçi üçün nəzərdə tutulub. Gözlənilməyən texniki istisna
    /// (DB sürücüsü, şəbəkə) isə ÜMUMİ mətnlə əvəzlənir: SQL/stack izi aşağı-icazəli
    /// operator ekranında görünməməlidir (pentest tapıntısı F-1).
    /// </summary>
    private static string Explain(Exception ex) => ex switch
    {
        UnauthorizedAccessException => UserFacingError.Describe(ex),
        InvalidOperationException => UserFacingError.Describe(ex),
        ArgumentException => UserFacingError.Describe(ex),
        _ => "Əməliyyat texniki səbəbdən tamamlanmadı — texniki loga baxın.",
    };

    private static string? Blank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static DateOnly? ToDateOnly(DateTime? value) =>
        value is { } d ? DateOnly.FromDateTime(d) : null;
}
