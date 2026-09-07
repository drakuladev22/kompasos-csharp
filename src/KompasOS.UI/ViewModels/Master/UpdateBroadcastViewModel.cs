using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Vendor;
using KompasOS.Core.Domain.Vendor;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Master;

/// <summary>
/// SPEC bölmə 8 — Məcburi versiya yeniləməsi əmri yayımı.
/// <para>
/// <b>Kütləvi rejim:</b> «bütün active tenant-lar» seçildikdə hər tenant üçün ayrı-ayrı UC çağırışı
/// aparılır — birgə qeyri-atomik davranış qəsdlidir. Bir tenant üçün əmr uğursuz olsa (məs. son 15
/// dəqiqə pəncərəsi keçib), digərləri saxlanılır və audit siyahısı UI-də göstərilir. Alternativ
/// «hamı və ya heç kim» kütləvi tranzaksiya idi — mərkəzi vendor DB-də uzun-lock yaradardı və bir
/// tenant-ın etibarsızlığı bütün roll-out-u dayandırardı.
/// </para>
/// </summary>
public partial class UpdateBroadcastViewModel : ObservableObject
{
    private readonly MasterLicensePanelUseCase _useCase;
    private readonly IMasterSession _session;
    private readonly ILogger<UpdateBroadcastViewModel> _log;

    public ObservableCollection<TenantChoice> TenantChoices { get; } = new();
    public ObservableCollection<BroadcastResultRow> Results { get; } = new();

    [ObservableProperty] private TenantChoice? _selectedTenant;
    [ObservableProperty] private bool _sendToAllActive;
    [ObservableProperty] private string _targetVersion = "";

    /// <summary>
    /// Paketin endirmə ünvanı. <b>HTTPS məcburidir</b> — müştəri tərəfi http:// linkini
    /// rədd edir (kompromis olunmuş manifest MITM üçün vektor olardı).
    /// </summary>
    [ObservableProperty] private string _downloadUrl = "";

    /// <summary>Paketin SHA-256 hash-i (64 simvol hex). `build-setup.ps1` onu çap edir.</summary>
    [ObservableProperty] private string _sha256 = "";
    [ObservableProperty] private DateTime _forceRestartDate = DateTime.Today;
    [ObservableProperty] private string _forceRestartTime = DateTime.Now.AddHours(1).ToString("HH:mm");
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    public int MinNoticeMinutes => (int)UpdateBroadcast.MinNoticePeriod.TotalMinutes;

    public UpdateBroadcastViewModel(
        MasterLicensePanelUseCase useCase,
        IMasterSession session,
        ILogger<UpdateBroadcastViewModel> log)
    {
        _useCase = useCase;
        _session = session;
        _log = log;
    }

    public async Task LoadAsync()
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
            _log.LogWarning(ex, "Tenant siyahısı yüklənə bilmədi");
            StatusMessage = "Tenant siyahısı yüklənmədi.";
        }
    }

    partial void OnTargetVersionChanged(string value) => IssueCommand.NotifyCanExecuteChanged();
    partial void OnSelectedTenantChanged(TenantChoice? value) => IssueCommand.NotifyCanExecuteChanged();
    partial void OnSendToAllActiveChanged(bool value) => IssueCommand.NotifyCanExecuteChanged();
    partial void OnForceRestartDateChanged(DateTime value) => IssueCommand.NotifyCanExecuteChanged();
    partial void OnForceRestartTimeChanged(string value) => IssueCommand.NotifyCanExecuteChanged();

    private bool CanIssue()
    {
        if (IsBusy) return false;
        if (string.IsNullOrWhiteSpace(TargetVersion)) return false;
        // Bunlarsız yayım MÜŞTƏRİYƏ ÇATMIR: manifest sətri onun bazasında yaradıla
        // bilmir və `AutoUpdateService` heç nə görmür. Düyməni açıq saxlamaq operatora
        // «yayıldı» illüziyası verərdi.
        if (string.IsNullOrWhiteSpace(DownloadUrl)) return false;
        if (string.IsNullOrWhiteSpace(Sha256)) return false;
        if (!SendToAllActive && (SelectedTenant is null || SelectedTenant.Id == Guid.Empty)) return false;
        if (!TryBuildForceMoment(out _)) return false;
        return true;
    }

    [RelayCommand(CanExecute = nameof(CanIssue))]
    private async Task IssueAsync()
    {
        if (_session.MasterActorId is not { } actor) return;
        if (!TryBuildForceMoment(out var when))
        {
            StatusMessage = $"Force-restart vaxtı ən azı {MinNoticeMinutes} dəqiqə gələcəkdə olmalıdır.";
            return;
        }
        var targets = SendToAllActive
            ? TenantChoices.Select(c => c.Id).Where(id => id != Guid.Empty).ToList()
            : new System.Collections.Generic.List<Guid> { SelectedTenant!.Id };

        Results.Clear();
        try
        {
            IsBusy = true;
            var ok = 0;
            foreach (var tenantId in targets)
            {
                try
                {
                    var res = await _useCase.TriggerForcedUpdateAsync(
                        actor, tenantId, TargetVersion.Trim(), when,
                        DownloadUrl.Trim(), Sha256.Trim()).ConfigureAwait(true);

                    // «Vendor tərəfdə əmr yazıldı» ilə «müştəri versiyanı görür» EYNİ
                    // ŞEY DEYİL — nəticə hər müştəri üçün ayrıca göstərilir.
                    Results.Add(new BroadcastResultRow(
                        tenantId, res.Outcome, DescribeOutcome(res.Outcome, res.TenantPush)));
                    if (res.Outcome == MasterOperationOutcome.Ok
                        && res.TenantPush?.Outcome == TenantLicensePushOutcome.Delivered) ok++;
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "TriggerForcedUpdate {Tenant}", tenantId);
                    Results.Add(new BroadcastResultRow(tenantId, MasterOperationOutcome.InvalidState, $"Xəta: {ex.GetType().Name}"));
                }
            }
            StatusMessage = $"{ok}/{targets.Count} müştəri bazasına yazıldı " +
                            "(qalanlarında versiya GÖRÜNMÜR — sətirlərə baxın).";
        }
        finally
        {
            IsBusy = false;
            IssueCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>
    /// Nəticəni İKİ mərhələ kimi göstərir: vendor tərəfli əmr və müştəri bazasına yazı.
    /// Əvvəl yalnız birincisi göstərilirdi və «OK — broadcast yayıldı» yazısı operatoru
    /// yanıldırdı: sətir vendor bazasında yaranırdı, müştəri isə heç nə görmürdü.
    /// </summary>
    internal static string DescribeOutcome(MasterOperationOutcome o, TenantLicensePushResult? push)
    {
        if (o != MasterOperationOutcome.Ok)
        {
            return o switch
            {
                MasterOperationOutcome.UntrustedClock => "Server saatı etibarsızdır",
                MasterOperationOutcome.NotFound => "Tenant tapılmadı",
                MasterOperationOutcome.InvalidState => "Aqreqat rədd etdi (bax audit)",
                _ => "Naməlum",
            };
        }

        return push?.Outcome switch
        {
            TenantLicensePushOutcome.Delivered => "✓ Müştəri bazasına yazıldı",
            TenantLicensePushOutcome.Queued => "⏳ Müştəri əlçatan deyil — YAYIM GETMƏDİ, yenidən cəhd edin",
            TenantLicensePushOutcome.NoEndpoint => "✗ Müştəri bazasının ünvanı qeyd olunmayıb",
            TenantLicensePushOutcome.Rejected => "✗ " + (push.MessageAz ?? "Müştəri bazası rədd etdi"),
            _ => "Yalnız vendor tərəfli əmr yazıldı — müştəri versiyanı görmür",
        };
    }

    private bool TryBuildForceMoment(out DateTimeOffset when)
    {
        when = default;
        if (!TimeSpan.TryParse(ForceRestartTime, out var tod)) return false;
        var local = ForceRestartDate.Date + tod;
        when = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUniversalTime();
        return when - DateTimeOffset.UtcNow >= UpdateBroadcast.MinNoticePeriod;
    }
}

public sealed record BroadcastResultRow(Guid TenantId, MasterOperationOutcome Outcome, string Description)
{
    public string TenantIdShort => TenantId.ToString("N")[..8];
    public bool IsOk => Outcome == MasterOperationOutcome.Ok;
}
