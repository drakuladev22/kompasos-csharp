using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Vendor;
using KompasOS.Core.Domain.Vendor;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Master;

/// <summary>
/// SPEC bölmə 8 — Master License Panel-in tenant siyahısı sıraları.
/// <para>
/// <b>Görmək = ola bilmək DEYİL:</b> siyahı Master aktoru tərəfindən açılsa da, hər əməliyyat
/// <see cref="MasterLicensePanelUseCase"/> daxilində <c>IMasterAuthGuard</c> ilə TƏKRAR yoxlanır.
/// UI-də dəyərin cache-dən gəlməsi hər sətir üçün "aktivləşdirmə/deaktivləşdirmə" düyməsini
/// tenant Root-un görə bilməsini deyil, YALNIZ Master seans-ında görünməsini nəzərdə tutur.
/// </para>
/// </summary>
public partial class TenantSubscriptionListViewModel : ObservableObject
{
    private readonly MasterLicensePanelUseCase _useCase;
    private readonly IMasterSession _session;
    private readonly ILogger<TenantSubscriptionListViewModel> _log;

    public ObservableCollection<TenantRowViewModel> All { get; } = new();
    public ObservableCollection<TenantRowViewModel> Filtered { get; } = new();
    public ObservableCollection<string> StatusOptions { get; } = new()
    {
        "Hamısı", "Active", "Grace", "Expired", "Blocked", "KillSwitched",
    };

    [ObservableProperty] private string _statusFilter = "Hamısı";
    [ObservableProperty] private bool _onlyExpiringSoon;
    [ObservableProperty] private TenantRowViewModel? _selected;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    public TenantSubscriptionListViewModel(
        MasterLicensePanelUseCase useCase,
        IMasterSession session,
        ILogger<TenantSubscriptionListViewModel> log)
    {
        _useCase = useCase;
        _session = session;
        _log = log;
    }

    public async Task LoadAsync()
    {
        if (_session.MasterActorId is not { } actor)
        {
            StatusMessage = "Master sessiyası tapılmadı — pəncərəni yenidən açın.";
            return;
        }
        try
        {
            IsBusy = true;
            StatusMessage = "Vendor DB-dən tenant siyahısı oxunur…";
            var tenants = await _useCase.ListTenantsAsync(actor).ConfigureAwait(true);
            All.Clear();
            foreach (var t in tenants) All.Add(new TenantRowViewModel(t));
            ApplyFilter();
            StatusMessage = $"{All.Count} tenant yükləndi.";
        }
        catch (UnauthorizedAccessException)
        {
            StatusMessage = "İcazə rədd edildi — mTLS sertifikatınız keçərli deyil.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Tenant siyahısı yüklənə bilmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    partial void OnStatusFilterChanged(string value) => ApplyFilter();
    partial void OnOnlyExpiringSoonChanged(bool value) => ApplyFilter();

    private void ApplyFilter()
    {
        Filtered.Clear();
        var soonThreshold = DateTimeOffset.UtcNow.AddDays(7);
        foreach (var row in All)
        {
            if (StatusFilter != "Hamısı" && row.Status.ToString() != StatusFilter) continue;
            if (OnlyExpiringSoon && row.NextCheckAt > soonThreshold) continue;
            Filtered.Add(row);
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private Task ActivateAsync() =>
        ChangeStatusAsync(TenantSubscriptionStatus.Active, "Tenant aktivləşdirilir");

    [RelayCommand]
    private Task DeactivateAsync() =>
        ChangeStatusAsync(TenantSubscriptionStatus.Blocked, "Tenant bloklanır");

    [RelayCommand]
    private Task ExtendGraceAsync() =>
        ChangeStatusAsync(TenantSubscriptionStatus.Grace, "Güzəşt pəncərəsi uzadılır");

    private async Task ChangeStatusAsync(TenantSubscriptionStatus target, string title)
    {
        if (Selected is null) { StatusMessage = "Əvvəlcə bir tenant seçin."; return; }
        if (_session.MasterActorId is not { } actor)
        {
            StatusMessage = "Master sessiyası bitib.";
            return;
        }
        // Səbəb minimum 10 simvol — TenantSubscription.MinReasonLength (aqreqat tələbi).
        var reason = ReasonInputWindow.Prompt(
            title,
            $"«{Selected.TenantId:N}» — statusu «{target}»-a keçirmək üçün səbəb yazın (min 10 simvol). " +
            "Bu mətn həm yerli, həm də uzaq vendor auditinə düşür.",
            TenantSubscription.MinReasonLength);
        if (reason is null) { StatusMessage = "Ləğv edildi."; return; }

        try
        {
            IsBusy = true;
            var result = await _useCase.SetSubscriptionStatusAsync(
                actor, Selected.TenantId, target, reason).ConfigureAwait(true);
            StatusMessage = result.Outcome switch
            {
                MasterOperationOutcome.Ok => $"Status dəyişildi: {target}",
                MasterOperationOutcome.UntrustedClock => "Server saatı etibarsızdır — əməliyyat rədd edildi.",
                MasterOperationOutcome.NotFound => "Tenant tapılmadı.",
                MasterOperationOutcome.InvalidState => "Aqreqat bu keçidi qəbul etmədi (bax audit).",
                _ => "Naməlum nəticə.",
            };
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "SetSubscriptionStatus xətası");
            StatusMessage = "Xəta: audit yolu uğursuz oldu (əməliyyat geri qaytarıldı).";
        }
        finally { IsBusy = false; }
    }
}

public partial class TenantRowViewModel : ObservableObject
{
    private readonly TenantSubscription _model;

    public TenantRowViewModel(TenantSubscription model)
    {
        _model = model;
    }

    public Guid TenantId => _model.TenantId;
    public string TenantIdShort => _model.TenantId.ToString("N")[..8];
    public string LicenseKey => _model.LicenseKey;
    public TenantSubscriptionStatus Status => _model.Status;
    public string StatusLabel => Status.ToString();
    public DateTimeOffset NextCheckAt => _model.NextCheckAt;
    public string NextCheckText => _model.NextCheckAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
    public string ActivationText => _model.ActivationDate.LocalDateTime.ToString("yyyy-MM-dd");
    public string LastChangeText => _model.LastChangedAt is { } t
        ? $"{t.LocalDateTime:yyyy-MM-dd HH:mm} — {_model.LastChangeReason}"
        : "—";
}
