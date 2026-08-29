using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.PosThresholds;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Documents;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.PosThresholds;

/// <summary>
/// SPEC Faza 4 — POS Səlahiyyət Siyasəti ekranı (Discount% + Void + Refund).
/// <see cref="PosThresholdUseCase"/>: CanManagePosThresholds + SELF-ESCALATION GUARD +
/// STRICT HIERARCHY GUARD (aktor öz-özünə və ya bərabər pilləyə hədd təyin edə bilməz).
/// </summary>
public partial class PosThresholdViewModel : ObservableObject
{
    public const int MinRevokeReasonLength = 10;

    private readonly PosThresholdUseCase _useCase;
    private readonly IEmployeeDirectory _directory;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<PosThresholdViewModel> _log;

    public Guid ScopeTenantId { get; set; } = Guid.Empty;

    public ObservableCollection<EmployeeChoice> Employees { get; } = new();

    /// <summary>Rol × Limit matrisi — skeleton. `IPosThresholdRepository.ListForTenantAsync`
    /// portu yaranana qədər in-memory işçi siyahısı üzərində scan edilir.</summary>
    public ObservableCollection<RoleMatrixRow> RoleMatrix { get; } = new();

    [ObservableProperty] private EmployeeChoice? _selectedEmployee;
    [ObservableProperty] private PosPermissionThreshold? _current;
    [ObservableProperty] private decimal _maxDiscountPct;
    [ObservableProperty] private bool _canVoid;
    [ObservableProperty] private bool _canRefund;
    [ObservableProperty] private string? _note;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string _existingStatus = "Sətir yoxdur";
    [ObservableProperty] private bool _hasExistingActive;

    public PosThresholdViewModel(
        PosThresholdUseCase useCase,
        IEmployeeDirectory directory,
        ICurrentActorContext actor,
        ILogger<PosThresholdViewModel> log)
    {
        _useCase = useCase;
        _directory = directory;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            var list = await _directory.ListActiveAsync(_actor.CurrentScope);
            Employees.Clear();
            foreach (var e in list.OrderBy(e => e.FullName))
                Employees.Add(new EmployeeChoice(e.Id, e.FullName));
            await BuildRoleMatrixAsync(list);
            StatusMessage = $"{Employees.Count} aktiv işçi.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşçi siyahısı alınmadı");
            StatusMessage = $"Xəta: {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    private async Task BuildRoleMatrixAsync(IReadOnlyList<KompasOS.Core.Interfaces.EmployeeSummary> employees)
    {
        RoleMatrix.Clear();
        // Rol üzrə qruplaşdır → hər rol üçün mövcud POS həddləri yığ (aktoru öz-özünə oxumamağı UC-si təmin edir).
        foreach (var g in employees.GroupBy(e => e.Role).OrderBy(g => (int)g.Key))
        {
            var thresholds = new List<KompasOS.Core.Domain.PosThresholds.PosPermissionThreshold>();
            foreach (var emp in g)
            {
                try
                {
                    if (emp.Id == _actor.ActorId) continue; // self-escalation guard UC-də — bura girmə
                    var t = await _useCase.GetThresholdAsync(ScopeTenantId, _actor.ActorId, emp.Id);
                    if (t is not null) thresholds.Add(t);
                }
                catch (UnauthorizedAccessException) { /* aktorun bu işçiyə çıxışı yoxdur — sətir görünmür */ }
                catch { /* in-memory scope boş ola bilər — sətri buraxma */ }
            }
            var avg = thresholds.Count > 0 ? thresholds.Average(t => t.MaxDiscountPct) : 0m;
            RoleMatrix.Add(new RoleMatrixRow(
                Role: g.Key,
                RoleName: g.Key.ToString(),
                EmployeeIds: g.Select(e => e.Id).ToArray(),
                EmployeeCount: g.Count(),
                AvgDiscount: avg,
                NewDiscount: avg,
                NewCanVoid: thresholds.Any(t => t.CanVoid),
                NewCanRefund: thresholds.Any(t => t.CanRefund)));
        }
    }

    [RelayCommand]
    private async Task ApplyMatrixRoleAsync(RoleMatrixRow? row)
    {
        if (row is null) return;
        try
        {
            IsBusy = true;
            int ok = 0, skipped = 0, failed = 0;
            foreach (var id in row.EmployeeIds)
            {
                try
                {
                    if (id == _actor.ActorId) { skipped++; continue; }
                    await _useCase.SetThresholdAsync(
                        _actor.CurrentStoreScope, Guid.NewGuid(),
                        ScopeTenantId, _actor.ActorId, id,
                        row.NewDiscount, row.NewCanVoid, row.NewCanRefund,
                        note: $"Rol matrisi: {row.RoleName}");
                    ok++;
                }
                catch (UnauthorizedAccessException) { skipped++; }
                catch (Exception ex)
                {
                    failed++;
                    _log.LogWarning(ex, "Rol matrisi tətbiqi uğursuz oldu {Id}", id);
                }
            }
            StatusMessage = $"{row.RoleName}: OK {ok}, hiyerarxiya/self skipped {skipped}, uğursuz {failed}.";
        }
        finally { IsBusy = false; }
    }

    partial void OnSelectedEmployeeChanged(EmployeeChoice? value) => _ = LoadThresholdAsync();

    private async Task LoadThresholdAsync()
    {
        Current = null;
        HasExistingActive = false;
        if (SelectedEmployee is null) return;

        try
        {
            IsBusy = true;
            Current = await _useCase.GetThresholdAsync(ScopeTenantId, _actor.ActorId, SelectedEmployee.Id);
            if (Current is null)
            {
                MaxDiscountPct = 0m;
                CanVoid = false;
                CanRefund = false;
                Note = null;
                ExistingStatus = "Sətir yoxdur — yeni yaradılacaq.";
            }
            else
            {
                MaxDiscountPct = Current.MaxDiscountPct;
                CanVoid = Current.CanVoid;
                CanRefund = Current.CanRefund;
                Note = Current.Note;
                HasExistingActive = Current.IsActive;
                ExistingStatus = Current.IsActive
                    ? $"Aktiv, son yeniləmə {Current.UpdatedAt:dd.MM.yyyy HH:mm} UTC"
                    : $"GERİ ALINIB {Current.DeactivatedAt:dd.MM.yyyy HH:mm} UTC";
            }
            StatusMessage = null;
        }
        catch (UnauthorizedAccessException uex) { StatusMessage = uex.Message; }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "POS həddi alınmadı");
            StatusMessage = $"Xəta: {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (SelectedEmployee is null) return;
        if (MaxDiscountPct < 0m || MaxDiscountPct > PosPermissionThreshold.MaxDiscountHardCeiling)
        {
            MessageBox.Show(
                $"Endirim faizi 0–{PosPermissionThreshold.MaxDiscountHardCeiling} arasında olmalıdır.",
                "Yanlış dəyər", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            IsBusy = true;
            var updated = await _useCase.SetThresholdAsync(
                _actor.CurrentStoreScope, Guid.NewGuid(),
                ScopeTenantId, _actor.ActorId, SelectedEmployee.Id,
                MaxDiscountPct, CanVoid, CanRefund, Note);
            Current = updated;
            HasExistingActive = updated.IsActive;
            ExistingStatus = $"Yenilədi — {updated.UpdatedAt:dd.MM.yyyy HH:mm} UTC";
            StatusMessage = $"«{SelectedEmployee.FullName}» üçün POS həddi yeniləndi.";
        }
        catch (UnauthorizedAccessException uex)
        {
            StatusMessage = uex.Message;
            MessageBox.Show(uex.Message, "Səlahiyyət", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (InvalidOperationException iex)
        {
            StatusMessage = iex.Message;
            MessageBox.Show(iex.Message, "Qayda pozuntusu", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "POS həddi yazılmadı");
            StatusMessage = $"Xəta: {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RevokeAsync()
    {
        if (SelectedEmployee is null || Current is null || !Current.IsActive) return;

        var reason = ReasonInputWindow.Prompt(
            "POS səlahiyyətini geri al",
            $"«{SelectedEmployee.FullName}» üçün POS səlahiyyəti soft-delete edilir. Səbəb " +
            $"(minimum {MinRevokeReasonLength} simvol):",
            MinRevokeReasonLength);
        if (reason is null) return;

        try
        {
            IsBusy = true;
            var updated = await _useCase.RevokeThresholdAsync(
                _actor.CurrentStoreScope, Guid.NewGuid(),
                ScopeTenantId, _actor.ActorId, SelectedEmployee.Id);
            Current = updated;
            HasExistingActive = false;
            ExistingStatus = $"GERİ ALINDI ({reason.Length} simvol səbəb yazıldı)";
            StatusMessage = $"«{SelectedEmployee.FullName}» üçün POS səlahiyyəti geri alındı.";
        }
        catch (UnauthorizedAccessException uex)
        {
            StatusMessage = uex.Message;
            MessageBox.Show(uex.Message, "Səlahiyyət", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "POS həddi geri alınmadı");
            StatusMessage = $"Xəta: {ex.Message}";
        }
        finally { IsBusy = false; }
    }
}

/// <summary>Rol × Limit matrisi sətri (skeleton). TODO(port):
/// <c>IPosThresholdRepository.ListForTenantAsync(tenantId, ct)</c> + rol-səviyyəli defolt anlayışı
/// əlavə olunanda bu tip da genişlənəcək (`RoleDefault` vs `PerEmployeeOverride` fərqi).</summary>
public sealed class RoleMatrixRow : System.ComponentModel.INotifyPropertyChanged
{
    private decimal _newDiscount;
    private bool _newCanVoid;
    private bool _newCanRefund;

    public RoleMatrixRow(
        KompasOS.Core.Domain.Auth.SystemRole Role,
        string RoleName,
        Guid[] EmployeeIds,
        int EmployeeCount,
        decimal AvgDiscount,
        decimal NewDiscount,
        bool NewCanVoid,
        bool NewCanRefund)
    {
        this.Role = Role;
        this.RoleName = RoleName;
        this.EmployeeIds = EmployeeIds;
        this.EmployeeCount = EmployeeCount;
        this.AvgDiscount = AvgDiscount;
        _newDiscount = NewDiscount;
        _newCanVoid = NewCanVoid;
        _newCanRefund = NewCanRefund;
    }

    public KompasOS.Core.Domain.Auth.SystemRole Role { get; }
    public string RoleName { get; }
    public Guid[] EmployeeIds { get; }
    public int EmployeeCount { get; }
    public decimal AvgDiscount { get; }

    public decimal NewDiscount { get => _newDiscount; set { _newDiscount = value; Notify(nameof(NewDiscount)); } }
    public bool NewCanVoid { get => _newCanVoid; set { _newCanVoid = value; Notify(nameof(NewCanVoid)); } }
    public bool NewCanRefund { get => _newCanRefund; set { _newCanRefund = value; Notify(nameof(NewCanRefund)); } }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string name) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
}
