using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Catalog;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Catalog;

/// <summary>
/// SPEC bölmə 4 — üç kataloq (İş Rejimi / Cərimə Növü / İcazə Növü) idarəetməsi.
/// <para>
/// <b>ÜÇ AYRI TAB, ÜÇ AYRI SƏLAHİYYƏT:</b> hər tab öz <see cref="Permission"/>-una görə
/// açılır (<c>CanManageWorkModes</c>, <c>CanManageFineTypes</c>, <c>CanManageLeaveTypes</c>).
/// Cərimə Növü qiymət təyin etdiyi üçün HR-a DEFOLT verilmir — anti-fraud sövdələşməsinin
/// qarşısını alır (bax use case başlığı).
/// </para>
/// <para>
/// <b>DELETE DÜYMƏSİ YOXDUR:</b> yalnız <c>Deaktiv et</c> — keçmiş cərimənin/icazənin
/// səbəbini «naməlum»a çevirmək audit izini əbədi qırardı.
/// </para>
/// <para>
/// <b>SPEC:</b> real <c>ICurrentActorContext.TenantId</c> gələnədək <see cref="ScopeTenantId"/>
/// FinesReviewViewModel-də olduğu kimi müvəqqəti debug scope-dur.
/// </para>
/// </summary>
public partial class CatalogManagementViewModel : ObservableObject
{
    private readonly CatalogManagementUseCase _uc;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<CatalogManagementViewModel> _log;

    public ObservableCollection<WorkModeRowViewModel> WorkModes { get; } = new();
    public ObservableCollection<FineTypeRowViewModel> FineTypes { get; } = new();
    public ObservableCollection<LeaveTypeRowViewModel> LeaveTypes { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private int _selectedTabIndex;

    // — WorkMode giriş sahələri —
    [ObservableProperty] private string _newWorkModeName = string.Empty;
    [ObservableProperty] private string _newWorkModeSchedule = string.Empty;

    // — FineType giriş sahələri —
    [ObservableProperty] private string _newFineTypeName = string.Empty;
    [ObservableProperty] private string _newFineTypeAmount = string.Empty;

    // — LeaveType giriş sahələri —
    [ObservableProperty] private string _newLeaveTypeName = string.Empty;
    [ObservableProperty] private string _newLeaveTypeDurationMin = string.Empty;

    /// <summary>SPEC: real ICurrentActorContext.TenantId gələnədək müvəqqəti debug scope.</summary>
    public Guid ScopeTenantId { get; set; } = Guid.Empty;

    public bool CanEditWorkModes => HasFlag(Permission.CanManageWorkModes);
    public bool CanEditFineTypes => HasFlag(Permission.CanManageFineTypes);
    public bool CanEditLeaveTypes => HasFlag(Permission.CanManageLeaveTypes);

    public CatalogManagementViewModel(
        CatalogManagementUseCase uc,
        ICurrentActorContext actor,
        ILogger<CatalogManagementViewModel> log)
    {
        _uc = uc; _actor = actor; _log = log;
    }

    /// <summary>Rol-defolt yoxlaması (sidebar naviqasiyası ilə eyni məntiq — defence-in-depth).</summary>
    private bool HasFlag(Permission p) =>
        PermissionCatalog.DefaultsByRole[_actor.ActorRole].Contains(p);

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Kataloqlar yüklənir…";

            WorkModes.Clear(); FineTypes.Clear(); LeaveTypes.Clear();

            if (CanEditWorkModes)
            {
                var wm = await _uc.ListWorkModesForManagementAsync(_actor.ActorId, ScopeTenantId);
                foreach (var w in wm) WorkModes.Add(new WorkModeRowViewModel(w));
            }
            if (CanEditFineTypes)
            {
                var ft = await _uc.ListFineTypesForManagementAsync(_actor.ActorId, ScopeTenantId);
                foreach (var f in ft) FineTypes.Add(new FineTypeRowViewModel(f));
            }
            if (CanEditLeaveTypes)
            {
                var lt = await _uc.ListLeaveTypesForManagementAsync(_actor.ActorId, ScopeTenantId);
                foreach (var l in lt) LeaveTypes.Add(new LeaveTypeRowViewModel(l));
            }

            StatusMessage = $"WorkMode: {WorkModes.Count}, FineType: {FineTypes.Count}, LeaveType: {LeaveTypes.Count}.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Kataloqlar yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    // ─────────────────────── WORK MODE ─────────────────────── //

    [RelayCommand]
    private async Task AddWorkModeAsync()
    {
        if (!CanEditWorkModes) return;
        var name = (NewWorkModeName ?? string.Empty).Trim();
        var sched = (NewWorkModeSchedule ?? string.Empty).Trim();
        if (name.Length == 0) { Warn("İş rejimi adı boş ola bilməz."); return; }
        try
        {
            var wm = new WorkMode(Guid.NewGuid(), ScopeTenantId, name, sched);
            await _uc.SaveWorkModeAsync(_actor.ActorId, wm);
            NewWorkModeName = string.Empty;
            NewWorkModeSchedule = string.Empty;
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("İş rejimi əlavə", ex); }
    }

    [RelayCommand]
    private async Task DeactivateWorkModeAsync(WorkModeRowViewModel? row)
    {
        if (row is null || !CanEditWorkModes) return;
        if (!Confirm($"«{row.Name}» iş rejimi deaktiv edilsin? (Silinmir — audit izi qorunur.)")) return;
        try { await _uc.DeactivateWorkModeAsync(_actor.ActorId, row.Id); await LoadAsync(); }
        catch (Exception ex) { HandleError("Deaktivasiya", ex); }
    }

    // ─────────────────────── FINE TYPE ─────────────────────── //

    [RelayCommand]
    private async Task AddFineTypeAsync()
    {
        if (!CanEditFineTypes) return;
        var name = (NewFineTypeName ?? string.Empty).Trim();
        if (name.Length == 0) { Warn("Cərimə növü adı boş ola bilməz."); return; }
        if (!TryParseMoney(NewFineTypeAmount, out var amount)) { Warn("Standart məbləğ düzgün deyil (məs. 5.00)."); return; }
        try
        {
            var ft = new FineTypeCatalogItem(Guid.NewGuid(), ScopeTenantId, name, amount);
            await _uc.SaveFineTypeAsync(_actor.ActorId, ft);
            NewFineTypeName = string.Empty; NewFineTypeAmount = string.Empty;
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("Cərimə növü əlavə", ex); }
    }

    [RelayCommand]
    private async Task DeactivateFineTypeAsync(FineTypeRowViewModel? row)
    {
        if (row is null || !CanEditFineTypes) return;
        if (!Confirm($"«{row.Name}» cərimə növü deaktiv edilsin? Keçmiş cərimələrə TƏSİR ETMİR.")) return;
        try { await _uc.DeactivateFineTypeAsync(_actor.ActorId, row.Id); await LoadAsync(); }
        catch (Exception ex) { HandleError("Deaktivasiya", ex); }
    }

    // ─────────────────────── LEAVE TYPE ─────────────────────── //

    [RelayCommand]
    private async Task AddLeaveTypeAsync()
    {
        if (!CanEditLeaveTypes) return;
        var name = (NewLeaveTypeName ?? string.Empty).Trim();
        if (name.Length == 0) { Warn("İcazə növü adı boş ola bilməz."); return; }
        if (!int.TryParse(NewLeaveTypeDurationMin, out var minutes) || minutes < 0)
        { Warn("Standart müddət mənfi olmayan tam ədəd olmalıdır (dəqiqə)."); return; }
        try
        {
            var lt = new LeaveTypeCatalogItem(Guid.NewGuid(), ScopeTenantId, name, minutes);
            await _uc.SaveLeaveTypeAsync(_actor.ActorId, lt);
            NewLeaveTypeName = string.Empty; NewLeaveTypeDurationMin = string.Empty;
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("İcazə növü əlavə", ex); }
    }

    [RelayCommand]
    private async Task DeactivateLeaveTypeAsync(LeaveTypeRowViewModel? row)
    {
        if (row is null || !CanEditLeaveTypes) return;
        if (!Confirm($"«{row.Name}» icazə növü deaktiv edilsin?")) return;
        try { await _uc.DeactivateLeaveTypeAsync(_actor.ActorId, row.Id); await LoadAsync(); }
        catch (Exception ex) { HandleError("Deaktivasiya", ex); }
    }

    // ─────────────────────── köməkçilər ─────────────────────── //

    private static bool TryParseMoney(string? text, out Money money)
    {
        money = Money.Zero;
        if (string.IsNullOrWhiteSpace(text)) return false;
        try { money = Money.Parse(text.Trim()); return !money.IsNegative; }
        catch { return false; }
    }

    private static bool Confirm(string msg) =>
        MessageBox.Show(msg, "Təsdiqləyin", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            == MessageBoxResult.Yes;

    private static void Warn(string msg) =>
        MessageBox.Show(msg, "Yoxlama", MessageBoxButton.OK, MessageBoxImage.Warning);

    private void HandleError(string action, Exception ex)
    {
        _log.LogWarning(ex, "Kataloq əməliyyatı uğursuz: {Action}", action);
        MessageBox.Show(ex.Message, $"{action} uğursuz oldu", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

public sealed class WorkModeRowViewModel
{
    public WorkModeRowViewModel(WorkMode wm) { _wm = wm; }
    private readonly WorkMode _wm;
    public Guid Id => _wm.Id;
    public string Name => _wm.Name;
    public string ScheduleLabel => _wm.ScheduleLabel;
    public bool IsActive => _wm.IsActive;
    public string StatusAz => _wm.IsActive ? "Aktiv" : "Deaktiv";
}

public sealed class FineTypeRowViewModel
{
    public FineTypeRowViewModel(FineTypeCatalogItem ft) { _ft = ft; }
    private readonly FineTypeCatalogItem _ft;
    public Guid Id => _ft.Id;
    public string Name => _ft.Name;
    public string AmountText => _ft.StandardAmount.ToString();
    public bool IsActive => _ft.IsActive;
    public string StatusAz => _ft.IsActive ? "Aktiv" : "Deaktiv";
}

public sealed class LeaveTypeRowViewModel
{
    public LeaveTypeRowViewModel(LeaveTypeCatalogItem lt) { _lt = lt; }
    private readonly LeaveTypeCatalogItem _lt;
    public Guid Id => _lt.Id;
    public string Name => _lt.Name;
    public int DefaultDurationMinutes => _lt.DefaultDurationMinutes;
    public bool IsActive => _lt.IsActive;
    public string StatusAz => _lt.IsActive ? "Aktiv" : "Deaktiv";
}
