using System;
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
            var list = await _directory.ListActiveAsync();
            Employees.Clear();
            foreach (var e in list.OrderBy(e => e.FullName))
                Employees.Add(new EmployeeChoice(e.Id, e.FullName));
            StatusMessage = $"{Employees.Count} aktiv işçi.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşçi siyahısı alınmadı");
            StatusMessage = $"Xəta: {ex.Message}";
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
            var updated = await _useCase.RevokeThresholdAsync(ScopeTenantId, _actor.ActorId, SelectedEmployee.Id);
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
