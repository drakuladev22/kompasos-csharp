using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using MaterialDesignThemes.Wpf;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels;

public partial class LoginViewModel : ObservableObject
{
    private readonly IEmployeeDirectory _directory;
    private readonly IAuthService _auth;
    private readonly INavigationService _nav;
    private readonly ICurrentActorContext _actor;
    private readonly SnackbarMessageQueue? _snackbar;
    private readonly ILogger<LoginViewModel> _log;

    public ObservableCollection<EmployeeSummary> Employees { get; } = new();

    [ObservableProperty] private EmployeeSummary? _selectedEmployee;
    [ObservableProperty] private string _pin = string.Empty;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isPinInvalid;
    [ObservableProperty] private TimeSpan? _lockoutRemaining;

    public LoginViewModel(IEmployeeDirectory directory, IAuthService auth, INavigationService nav, ICurrentActorContext actor, ILogger<LoginViewModel> log, SnackbarMessageQueue? snackbar = null)
    {
        _directory = directory;
        _auth = auth;
        _nav = nav;
        _actor = actor;
        _log = log;
        _snackbar = snackbar;
    }

    /// <summary>UI görünəndə çağırılır.</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            IsBusy = true;
            StatusMessage = "İşçilər yüklənir…";
            Employees.Clear();
            var list = await _directory.ListActiveAsync(_actor.CurrentScope, cancellationToken);
            foreach (var e in list) Employees.Add(e);
            StatusMessage = list.Count > 0 ? $"{list.Count} işçi tapıldı." : "İşçi siyahısı boşdur (RLS və ya boş DB).";
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "İşçi siyahısı yüklənə bilmədi");
            StatusMessage = "İşçi siyahısı yüklənə bilmədi. Bağlantını yoxla.";
            _snackbar?.Enqueue("DB bağlantısı: hazırda offline (yalnız kioskda çalışır)");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void AppendDigit(string digit)
    {
        if (Pin.Length >= 8) return;
        Pin += digit;
        IsPinInvalid = false;
    }

    [RelayCommand]
    private void Backspace()
    {
        if (Pin.Length == 0) return;
        Pin = Pin[..^1];
        IsPinInvalid = false;
    }

    [RelayCommand]
    private void ClearPin()
    {
        Pin = string.Empty;
        IsPinInvalid = false;
    }

    [RelayCommand]
    private async Task SubmitAsync()
    {
        if (SelectedEmployee is null)
        {
            StatusMessage = "Əvvəl işçini seçin.";
            return;
        }
        if (Pin.Length < 4)
        {
            StatusMessage = "PIN ən azı 4 rəqəm olmalıdır.";
            IsPinInvalid = true;
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Yoxlanılır…";
            var r = await _auth.AuthenticateAsync(SelectedEmployee.Id, Pin, totpCode: null).ConfigureAwait(false);
            switch (r.Outcome)
            {
                case AuthOutcome.Success:
                    _log.LogInformation("Login uğurlu: {User}", SelectedEmployee.Id);
                    StatusMessage = "Uğurlu — səhifəyə keçid…";
                    Pin = string.Empty;
                    ApplyAuthenticatedActor(SelectedEmployee);
                    RouteAfterLogin(SelectedEmployee.Role);
                    break;
                case AuthOutcome.InvalidCredentials:
                    StatusMessage = "PIN səhvdir. Yenidən yoxlayın.";
                    IsPinInvalid = true;
                    Pin = string.Empty;
                    break;
                case AuthOutcome.LockedOut:
                    LockoutRemaining = r.LockoutRemaining;
                    StatusMessage = $"Hesab kilidli. {r.LockoutRemaining?.TotalMinutes:F0} dəqiqə gözlə.";
                    IsPinInvalid = true;
                    Pin = string.Empty;
                    break;
                case AuthOutcome.TotpRequired:
                    StatusMessage = "2FA kodu tələb olunur (bu ekran hələ yoxdur).";
                    break;
                case AuthOutcome.TotpInvalid:
                    StatusMessage = "2FA kodu səhvdir.";
                    IsPinInvalid = true;
                    break;
                case AuthOutcome.Deactivated:
                    StatusMessage = "Hesab deaktiv edilib. HR-la əlaqə saxlayın.";
                    break;
            }
        }
        catch (Exception ex)
        {
            // Fail-closed: DB down / lisenziya invalid / gözlənilməz exception — login ekranında qal,
            // istifadəçini snackbar-la məlumatlandır. NavigasiyanI GERI QAYITMA.
            _log.LogError(ex, "Login exception");
            StatusMessage = "Xəta baş verdi. Log-a baxın.";
            _snackbar?.Enqueue("Giriş uğursuz oldu — bağlantını yoxla və yenidən cəhd et");
        }
        finally { IsBusy = false; }
    }

    private void ApplyAuthenticatedActor(EmployeeSummary emp)
    {
        // Real tenant/store scope portal-ları hələ Login PIN axınına qoşulmayıb (bax
        // ICurrentActorContext yorumu). Hazırda mövcud placeholder tenant scope-u yenidən
        // istifadə edirik; StoreScope isə RBAC qaydasına görə seçilir:
        //   Seller / CameraOperator → SingleStore  (kiosk-bound tək mağaza)
        //   StoreManager           → ForStores    (1 mağaza, gələcəkdə cluster)
        //   HR/CEO/Root/Admin      → AllStores    (şəbəkə səviyyəsi)
        var tenantScope = _actor.CurrentScope;
        var storeScope = emp.Role switch
        {
            SystemRole.Seller or SystemRole.CameraOperator when emp.StoreId is { } sid =>
                StoreScope.SingleStore(tenantScope, sid),
            SystemRole.StoreManager when emp.StoreId is { } sid =>
                StoreScope.ForStores(tenantScope, new[] { sid }),
            _ => StoreScope.AllStores(tenantScope)
        };
        _actor.SetAuthenticatedActor(emp.Id, emp.Role, tenantScope, storeScope);
    }

    private void RouteAfterLogin(SystemRole role)
    {
        // Seller və CameraOperator → kiosk (tam-ekran, sidebar-sız).
        // Digərləri (HR/CEO/Root/StoreManager/Admin) → admin dashboard.
        var route = role is SystemRole.Seller or SystemRole.CameraOperator ? "kiosk" : "admin";
        _nav.NavigateTo(route);
    }
}
