using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Vendor;
using KompasOS.Core.Domain.Vendor;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Master;

/// <summary>
/// SPEC bölmə 8 — Kill-switch əmri 4 addımlı sihirbaz.
/// <para>
/// <b>Struktur zəmanətlər:</b> addımlar ardıcıllığı SIRALI keçilir; hər «Növbəti» keçidi validasiya
/// qapısıdır. Bir addımı keçib növbəti üçün lazım olanı boş buraxmaq mümkün deyil — kod tərəfi
/// aqreqatın konstruktoru ilə bir daha yoxlanır (SPEC şəffaflıq maddəsi: 4 şərtin hər biri
/// obyekt yaradılan andan garantiyalıdır).
/// </para>
/// <para>
/// <b>Data export təsdiqi:</b> «müştəri məlumatlarını götürüb?» checkbox işarələnməsə "TƏSDIQ EDIRƏM"
/// düyməsi aktivləşmir. Bu UI davranışı domendəki üçüncü şərti (bax <see cref="KillSwitchOrder"/>)
/// təkrar edir — biri UI-un unutması, digəri Master aktorunun sükutla keçməsi ehtimalını bloklayır.
/// </para>
/// </summary>
public partial class KillSwitchOrderWizardViewModel : ObservableObject
{
    private readonly MasterLicensePanelUseCase _useCase;
    private readonly IMasterSession _session;
    private readonly ILogger<KillSwitchOrderWizardViewModel> _log;

    public ObservableCollection<TenantChoice> TenantChoices { get; } = new();

    [ObservableProperty] private int _stepIndex;
    [ObservableProperty] private TenantChoice? _selectedTenant;
    [ObservableProperty] private string _reason = string.Empty;
    [ObservableProperty] private string _dataExportUrl = string.Empty;
    [ObservableProperty] private bool _dataExportDelivered;
    [ObservableProperty] private DateTime _effectiveDate = DateTime.Today.AddDays(2);
    [ObservableProperty] private string _effectiveTime = "10:00";
    [ObservableProperty] private string _literalConfirmation = string.Empty;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isCompleted;

    public const string ExpectedLiteral = "TƏSDIQ EDIRƏM";
    public int ReasonMinLength => KillSwitchOrder.MinReasonLength;
    public int ReasonRemaining => Math.Max(0, ReasonMinLength - (Reason?.Trim().Length ?? 0));

    public KillSwitchOrderWizardViewModel(
        MasterLicensePanelUseCase useCase,
        IMasterSession session,
        ILogger<KillSwitchOrderWizardViewModel> log)
    {
        _useCase = useCase;
        _session = session;
        _log = log;
    }

    public async Task LoadTenantsAsync()
    {
        if (_session.MasterActorId is not { } actor) return;
        try
        {
            var tenants = await _useCase.ListTenantsAsync(actor).ConfigureAwait(true);
            TenantChoices.Clear();
            foreach (var t in tenants)
                TenantChoices.Add(new TenantChoice(t.TenantId, $"{t.TenantId:N} · {t.Status}"));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Tenant siyahısı yüklənmədi");
            StatusMessage = "Tenant siyahısı yüklənmədi.";
        }
    }

    partial void OnReasonChanged(string value)
    {
        OnPropertyChanged(nameof(ReasonRemaining));
        SubmitCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedTenantChanged(TenantChoice? value) => NextCommand.NotifyCanExecuteChanged();
    partial void OnDataExportUrlChanged(string value) => NextCommand.NotifyCanExecuteChanged();
    partial void OnDataExportDeliveredChanged(bool value) { NextCommand.NotifyCanExecuteChanged(); SubmitCommand.NotifyCanExecuteChanged(); }
    partial void OnEffectiveDateChanged(DateTime value) => NextCommand.NotifyCanExecuteChanged();
    partial void OnEffectiveTimeChanged(string value) => NextCommand.NotifyCanExecuteChanged();
    partial void OnLiteralConfirmationChanged(string value) => SubmitCommand.NotifyCanExecuteChanged();

    private bool CanGoNext() => StepIndex switch
    {
        0 => SelectedTenant is not null && SelectedTenant.Id != Guid.Empty,
        1 => (Reason ?? string.Empty).Trim().Length >= ReasonMinLength,
        2 => !string.IsNullOrWhiteSpace(DataExportUrl) && DataExportDelivered,
        3 => TryBuildEffectiveMoment(out _),
        _ => false,
    };

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private void Next() { if (StepIndex < 4) StepIndex++; }

    [RelayCommand]
    private void Back() { if (StepIndex > 0) StepIndex--; }

    private bool CanSubmit()
    {
        if (IsBusy || IsCompleted) return false;
        if (StepIndex != 4) return false;
        if (SelectedTenant is null || SelectedTenant.Id == Guid.Empty) return false;
        if ((Reason ?? string.Empty).Trim().Length < ReasonMinLength) return false;
        if (string.IsNullOrWhiteSpace(DataExportUrl) || !DataExportDelivered) return false;
        if (!TryBuildEffectiveMoment(out _)) return false;
        if ((LiteralConfirmation ?? string.Empty).Trim() != ExpectedLiteral) return false;
        return true;
    }

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private async Task SubmitAsync()
    {
        if (_session.MasterActorId is not { } actor)
        {
            StatusMessage = "Master sessiyası bitib.";
            return;
        }
        if (SelectedTenant is null) return;
        if (!TryBuildEffectiveMoment(out var effective))
        {
            StatusMessage = "Effective_at ən azı 24 saat gələcəkdə olmalıdır.";
            return;
        }
        try
        {
            IsBusy = true;
            var result = await _useCase.IssueKillSwitchAsync(
                actor, SelectedTenant.Id, effective, DataExportUrl.Trim(), Reason.Trim())
                .ConfigureAwait(true);
            switch (result.Outcome)
            {
                case MasterOperationOutcome.Ok:
                    IsCompleted = true;
                    StatusMessage = $"Kill-switch əmri qəbul edildi. Order ID: {result.Order?.Id:N}. " +
                                    $"İcra {effective.LocalDateTime:yyyy-MM-dd HH:mm}-da.";
                    break;
                case MasterOperationOutcome.UntrustedClock:
                    StatusMessage = "Server saatı etibarsızdır — əmr saxlanmadı.";
                    break;
                case MasterOperationOutcome.NotFound:
                    StatusMessage = "Tenant tapılmadı.";
                    break;
                case MasterOperationOutcome.InvalidState:
                    StatusMessage = "Aqreqat şərtlərdən birini rədd etdi (bax audit).";
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Kill-switch xətası");
            StatusMessage = "Xəta: uzaq vendor auditi möhürlənə bilmədi — əmr yaradılmadı.";
        }
        finally
        {
            IsBusy = false;
            SubmitCommand.NotifyCanExecuteChanged();
        }
    }

    private bool TryBuildEffectiveMoment(out DateTimeOffset effective)
    {
        effective = default;
        if (!TimeSpan.TryParse(EffectiveTime, out var tod)) return false;
        var local = EffectiveDate.Date + tod;
        effective = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUniversalTime();
        var minAllowed = DateTimeOffset.UtcNow + KillSwitchOrder.MinNoticePeriod;
        return effective >= minAllowed;
    }
}
