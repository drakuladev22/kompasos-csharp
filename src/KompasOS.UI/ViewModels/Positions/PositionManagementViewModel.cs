using System;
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
using KompasOS.UI.Views.Positions;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Positions;

/// <summary>
/// SPEC bölmə 3 / Faza 5 — Custom rol CRUD ekranı. Yalnız Root/CEO görür
/// (<see cref="Permission.CanManagePositions"/>, <see cref="PositionManagementUseCase"/>
/// öz-özünə iki-qat yoxlayır: flag + rol pilləsi).
/// <para>
/// <b>Flag toggle qapıları:</b> sistem rolları <see cref="RoleSummary.IsEditable"/>=<c>false</c>
/// ilə oxu-yönlü göstərilir — hardlock qorumalarını yan keçmək mümkün deyil (DiscordSTYLE toggle
/// UI-si custom rollar üçün v-2 iterasiyasında bu ekrana əlavə olunacaq; hazırda flag redaktoru
/// növbəti mərhələdədir və düymə informativ mesaj göstərir).
/// </para>
/// </summary>
public partial class PositionManagementViewModel : ObservableObject
{
    private readonly PositionManagementUseCase _positions;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<PositionManagementViewModel> _log;

    public ObservableCollection<RoleRow> Roles { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>SPEC: real ICurrentActorContext.TenantId gələnədək müvəqqəti debug scope.</summary>
    public Guid ScopeTenantId { get; set; } = Guid.Empty;

    public PositionManagementViewModel(
        PositionManagementUseCase positions,
        ICurrentActorContext actor,
        ILogger<PositionManagementViewModel> log)
    {
        _positions = positions;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Rollar yüklənir…";
            var actor = SynthActor();
            var list = await _positions.ListRolesAsync(ScopeTenantId, actor);

            Roles.Clear();
            foreach (var r in list.OrderBy(r => r.Position.Priority).ThenBy(r => r.Position.NameAz))
                Roles.Add(new RoleRow(r));

            StatusMessage = Roles.Count > 0
                ? $"{Roles.Count} rol (sistem + custom)."
                : "Hələ heç bir rol qeydiyyatda deyil (in-memory fallback boşdur).";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Rol siyahısı yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    private bool CanManage() =>
        (_actor.ActorRole == SystemRole.Root || _actor.ActorRole == SystemRole.Ceo)
        && PermissionCatalog.DefaultsByRole[_actor.ActorRole].Contains(Permission.CanManagePositions);

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task CreateRole()
    {
        var code = ReasonInputWindow.Prompt(
            "Yeni rol kodu",
            "İngilis hərfləri ilə qısa kod (məsələn KASSIR_SR). Sistem rol adları qadağandır.",
            PositionManagementUseCase.MinRoleNameLength);
        if (code is null) return;

        var name = ReasonInputWindow.Prompt(
            "Rol adı (AZ)",
            "İstifadəçiyə göstəriləcək ad. 2..80 simvol.",
            PositionManagementUseCase.MinRoleNameLength);
        if (name is null) return;

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            // Defolt: Satıcı pilləsi — Root/CEO sonradan flag verib gücləndirə bilər.
            var draft = new RoleDraft(code, name, SystemRole.Seller);
            var created = await _positions.CreateRoleAsync(ScopeTenantId, actor, draft);
            StatusMessage = $"Yaradıldı: {created.NameAz} ({created.Code}).";
            await LoadAsync();
        }
        catch (Exception ex) { Warn(ex, "Rol yaradılması uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task Deactivate(RoleRow row)
    {
        if (row is null) return;
        if (!row.IsEditable)
        {
            MessageBox.Show("Sistem rolu deaktiv edilə bilməz.", "İcazə verilmir",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var confirm = MessageBox.Show(
            $"«{row.NameAz}» rolu deaktiv edilsin? Bu rolda olan işçilər yenidən təyin olunmalıdır.",
            "Rolu deaktiv et", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            await _positions.DeactivateRoleAsync(ScopeTenantId, actor, row.Id);
            StatusMessage = $"Deaktiv edildi: {row.NameAz}.";
            await LoadAsync();
        }
        catch (Exception ex) { Warn(ex, "Rol deaktivasiyası uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task EditFlagsAsync(RoleRow row)
    {
        if (row is null) return;
        try
        {
            IsBusy = true;
            var actor = SynthActor();
            var target = row.Position;
            var changed = FlagGridWindow.ShowFor(_positions, ScopeTenantId, target, actor, actor.Position);
            if (changed)
            {
                StatusMessage = $"«{row.NameAz}» üçün flag matrisi yeniləndi.";
                await LoadAsync();
            }
        }
        catch (Exception ex) { Warn(ex, "Flag matrisi açıla bilmədi"); }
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

public sealed class RoleRow
{
    public RoleRow(RoleSummary s)
    {
        Position = s.Position;
        Id = s.Position.Id;
        Code = s.Position.Code;
        NameAz = s.Position.NameAz;
        Effective = s.Position.EffectiveSystemRole.ToString();
        IsSystem = s.Position.IsSystem;
        IsEditable = s.IsEditable;
        FlagCount = s.FlagCount;
        BadgeText = s.Position.IsSystem ? "Sistem" : "Custom";
    }
    public Position Position { get; }
    public Guid Id { get; }
    public string Code { get; }
    public string NameAz { get; }
    public string Effective { get; }
    public bool IsSystem { get; }
    public bool IsEditable { get; }
    public int FlagCount { get; }
    public string BadgeText { get; }
}
