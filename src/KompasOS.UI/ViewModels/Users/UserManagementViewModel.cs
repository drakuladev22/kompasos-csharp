using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using KompasOS.UI.Views.Users;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Users;

/// <summary>
/// SPEC bölmə 3, 5 / Faza 6 — İşçi lifecycle (create/deactivate/reactivate/reset PIN/reset password/
/// change position) ekranının ViewModel-i. <see cref="UserManagementUseCase"/>-ə həvalə edir;
/// icazə/audit qərarları domen tərəfindədir, biz yalnız mesajları göstəririk.
/// <para>
/// <b>Görmək = səlahiyyət:</b> sidebar bu ekranı yalnız <see cref="Permission.CanManageEmployees"/>
/// icazəsi olan rollara göstərir (Root/CEO/Admin/HrAdmin). Düymə-səviyyəli defence-in-depth
/// <see cref="CanManage"/>-də təkrar yoxlanır.
/// </para>
/// <para>
/// <b>Actor Employee sintezi:</b> real admin-tier login <see cref="ICurrentActorContext"/>-i
/// dolduranadək (bax <c>FinesReviewViewModel</c>-dəki eyni müvəqqəti pattern) burada aktor
/// obyekti <see cref="Position.CreateSystemRole"/> + rol-defolt icazə çantası ilə sintez olunur —
/// UC-in <see cref="Employee.HasPermission"/> yoxlaması <see cref="PermissionCatalog.DefaultsByRole"/>-a
/// düşür və doğru cavab verir.
/// </para>
/// </summary>
public partial class UserManagementViewModel : ObservableObject
{
    private readonly IEmployeeDirectory _directory;
    private readonly UserManagementUseCase _users;
    private readonly IPinHasher _hasher;
    private readonly IPositionRepository _positions;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<UserManagementViewModel> _log;

    public ObservableCollection<EmployeeRow> Employees { get; } = new();

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private EmployeeRow? _selectedEmployee;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>SPEC: real ICurrentActorContext.TenantId gələnədək müvəqqəti debug scope.</summary>
    public Guid ScopeTenantId { get; set; } = Guid.Empty;

    public UserManagementViewModel(
        IEmployeeDirectory directory,
        UserManagementUseCase users,
        IPinHasher hasher,
        IPositionRepository positions,
        ICurrentActorContext actor,
        ILogger<UserManagementViewModel> log)
    {
        _directory = directory;
        _users = users;
        _hasher = hasher;
        _positions = positions;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "İşçilər yüklənir…";
            var list = await _directory.ListActiveAsync(_actor.CurrentScope);

            Employees.Clear();
            var search = SearchText?.Trim();
            foreach (var s in list)
            {
                if (!string.IsNullOrEmpty(search)
                    && s.FullName.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                Employees.Add(new EmployeeRow(s));
            }
            StatusMessage = $"{Employees.Count} aktiv işçi.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşçi siyahısı yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    partial void OnSearchTextChanged(string value) => _ = LoadAsync();

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    /// <summary>Defence-in-depth: sidebar süzgəci pozulsa belə düymələr işlənmir.</summary>
    private bool CanManage() =>
        PermissionCatalog.DefaultsByRole[_actor.ActorRole].Contains(Permission.CanManageEmployees);

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task ResetPin(EmployeeRow row)
    {
        if (row is null) return;
        var pin = ReasonInputWindow.Prompt(
            "PIN sıfırla",
            $"«{row.FullName}» üçün yeni 4 rəqəmli PIN daxil edin. İşçi ilk girişdə dəyişməli olacaq.",
            minLength: 4);
        if (pin is null) return;

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            var hash = _hasher.Hash(pin);
            await _users.ResetPinAsync(ScopeTenantId, actor, row.Id, hash);
            StatusMessage = $"PIN sıfırlandı: {row.FullName}.";
        }
        catch (Exception ex) { Warn(ex, "PIN sıfırlama uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task ResetPassword(EmployeeRow row)
    {
        if (row is null) return;
        var pw = ReasonInputWindow.Prompt(
            "Şifrə sıfırla",
            $"«{row.FullName}» üçün yeni müvəqqəti şifrə. İşçi ilk girişdə dəyişməli olacaq.",
            minLength: 8);
        if (pw is null) return;

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            var hash = _hasher.Hash(pw);
            await _users.ResetPasswordAsync(ScopeTenantId, actor, row.Id, hash);
            StatusMessage = $"Şifrə sıfırlandı: {row.FullName}.";
        }
        catch (Exception ex) { Warn(ex, "Şifrə sıfırlama uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task Deactivate(EmployeeRow row)
    {
        if (row is null) return;
        var reason = ReasonInputWindow.Prompt(
            "İşçini deaktiv et",
            $"«{row.FullName}» deaktiv edilir (soft delete — cərimə/xal tarixçəsi qalır). Səbəb " +
            $"(minimum {UserManagementUseCase.MinStatusChangeReasonLength} simvol):",
            UserManagementUseCase.MinStatusChangeReasonLength);
        if (reason is null) return;

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            await _users.DeactivateAsync(ScopeTenantId, actor, row.Id, reason);
            StatusMessage = $"Deaktiv edildi: {row.FullName}.";
            await LoadAsync();
        }
        catch (Exception ex) { Warn(ex, "Deaktivasiya uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task Reactivate(EmployeeRow row)
    {
        if (row is null) return;
        var reason = ReasonInputWindow.Prompt(
            "İşçini bərpa et",
            $"«{row.FullName}» yenidən aktivləşdirilir. Səbəb " +
            $"(minimum {UserManagementUseCase.MinStatusChangeReasonLength} simvol):",
            UserManagementUseCase.MinStatusChangeReasonLength);
        if (reason is null) return;

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            await _users.ReactivateAsync(ScopeTenantId, actor, row.Id, reason);
            StatusMessage = $"Bərpa edildi: {row.FullName}.";
            await LoadAsync();
        }
        catch (Exception ex) { Warn(ex, "Bərpa uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    /// <summary>Vəzifə dəyişikliyi — hazırda hədəf rolu <see cref="SystemRole"/> siyahısından
    /// seçilir; custom rol seçici <see cref="PositionManagementViewModel"/>-in yaratdığı rollardan
    /// gələndə (v-2 iterasiyasında) buraya inject olunacaq.</summary>
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task ChangePosition(EmployeeRow row)
    {
        if (row is null) return;
        // Sadə seçim: aktordan aşağı sistem rolları arasında birini gözlə.
        var candidates = Enum.GetValues<SystemRole>()
            .Where(r => (int)r > (int)_actor.ActorRole)
            .ToList();
        if (candidates.Count == 0)
        {
            MessageBox.Show("Aşağı pilləli rol yoxdur.", "Vəzifə dəyişikliyi",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var picked = ReasonInputWindow.Prompt(
            "Vəzifə dəyişdir",
            $"Yeni rol kodu daxil edin. Yol verilənlər: {string.Join(", ", candidates)}",
            minLength: 3);
        if (picked is null) return;

        if (!Enum.TryParse<SystemRole>(picked.Trim(), true, out var target)
            || !candidates.Contains(target))
        {
            MessageBox.Show("Rol tanınmadı və ya bu aktora icazə verilmir.", "Vəzifə dəyişikliyi",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            var newPosition = Position.CreateSystemRole(target);
            await _users.ChangePositionAsync(ScopeTenantId, actor, row.Id, newPosition);
            StatusMessage = $"Vəzifə dəyişdirildi: {row.FullName} → {target}.";
            await LoadAsync();
        }
        catch (Exception ex) { Warn(ex, "Vəzifə dəyişikliyi uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task CreateEmployeeAsync()
    {
        try
        {
            IsBusy = true;
            var actor = SynthActor();
            var (created, pin) = await NewEmployeeWindow.PromptAsync(
                _users, _hasher, _positions, _directory, ScopeTenantId, actor);
            if (created is null) return;

            StatusMessage = $"Yaradıldı: {created.FullName} (PIN yalnız bir dəfə göstərildi).";
            await LoadAsync();
        }
        catch (Exception ex) { Warn(ex, "Yeni işçi yaradıla bilmədi"); }
        finally { IsBusy = false; }
    }

    private Employee SynthActor()
    {
        var position = Position.CreateSystemRole(_actor.ActorRole);
        return new Employee(
            employeeId: _actor.ActorId,
            tenantId: ScopeTenantId,
            position: position,
            name: new EmployeeName("Aktor", "Sessiya"),
            hasPassword: true);
    }

    private void Warn(Exception ex, string title)
    {
        _log.LogWarning(ex, title);
        MessageBox.Show(ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

public sealed class EmployeeRow
{
    public EmployeeRow(EmployeeSummary summary)
    {
        Id = summary.Id;
        FullName = summary.FullName;
        RoleName = summary.Role.ToString();
        Position = summary.Position ?? summary.Role.ToString();
    }
    public Guid Id { get; }
    public string FullName { get; }
    public string RoleName { get; }
    public string Position { get; }
}
