using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Rewards;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Rewards;

/// <summary>
/// «Hədiyyə Sorğuları» — hədiyyə ilə məşğul olan şəxsin növbəsi.
///
/// <para>
/// <b>Qapı — <see cref="Permission.CanFulfilRewards"/></b>: defolt CEO; Root flag-i başqasına
/// verəndə həm bu ekran, həm yeni sorğu bildirişi ona keçir (alıcılar canlı səlahiyyətdəndir).
/// </para>
///
/// <para>
/// <b>Hər düymə öz SƏTRİNİ daşıyır</b> (<c>CommandParameter</c>), seçimdən oxumur. Canlı QA-da
/// (2026-09-28) qərardan sonra seçim avtomatik növbəti sətrə keçdi və ikinci klik başqa işçinin
/// sorğusunu təsdiqlədi — sətir-üstü düymədə bu mümkün deyil.
/// </para>
/// </summary>
public partial class RewardRequestsViewModel : ObservableObject
{
    private readonly RewardRedemptionUseCase _uc;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<RewardRequestsViewModel> _log;

    public ObservableCollection<RewardRequestQueueRow> Requests { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    public bool CanFulfil => _actor.HasPermission(Permission.CanFulfilRewards);

    /// <summary>Rədd səbəbi dialoqu — testdə əvəz olunur.</summary>
    public Func<string, string, int, string?> ReasonPrompt { get; set; } =
        (title, message, minLength) => ReasonInputWindow.Prompt(title, message, minLength);

    public RewardRequestsViewModel(RewardRedemptionUseCase uc, ICurrentActorContext actor, ILogger<RewardRequestsViewModel> log)
    {
        _uc = uc ?? throw new ArgumentNullException(nameof(uc));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task LoadAsync()
    {
        if (IsBusy) return;
        try
        {
            IsBusy = true;
            Requests.Clear();
            if (!CanFulfil)
            {
                StatusMessage = "Hədiyyə sorğularını icra etmək səlahiyyətiniz yoxdur.";
                return;
            }

            var rows = await _uc.ListQueueAsync(_actor.ActingScope.TenantId, _actor.ActorId, _actor.CurrentStoreScope)
                .ConfigureAwait(true);
            foreach (var r in rows) Requests.Add(new RewardRequestQueueRow(r, _actor.ActorId));
            StatusMessage = Requests.Count > 0 ? $"{Requests.Count} açıq sorğu." : "Açıq hədiyyə sorğusu yoxdur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "REWARD_QUEUE_LOAD_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Sorğular yüklənmədi");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand] private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private Task ApproveAsync(RewardRequestQueueRow? row) =>
        DecideAsync(row, "təsdiqləndi — hazırlanır",
            (tenant, id) => _uc.ApproveAsync(tenant, _actor.ActorId, _actor.CurrentStoreScope, id));

    [RelayCommand]
    private Task FulfilAsync(RewardRequestQueueRow? row) =>
        DecideAsync(row, "göndərildi",
            (tenant, id) => _uc.FulfilAsync(tenant, _actor.ActorId, _actor.CurrentStoreScope, id));

    [RelayCommand]
    private Task RejectAsync(RewardRequestQueueRow? row)
    {
        if (row is null) return Task.CompletedTask;
        var reason = ReasonPrompt("Hədiyyə sorğusunu rədd et",
            $"{row.EmployeeName} — «{row.RewardName}». Səbəb işçiyə göstəriləcək, xalları geri qaytarılacaq.",
            RewardRedemption.MinRejectReasonLength);
        if (reason is null) return Task.CompletedTask;
        return DecideAsync(row, "rədd edildi — xal geri qaytarıldı",
            (tenant, id) => _uc.RejectAsync(tenant, _actor.ActorId, _actor.CurrentStoreScope, id, reason));
    }

    private async Task DecideAsync(
        RewardRequestQueueRow? row, string doneText, Func<Guid, Guid, Task<RedemptionDecisionOutcome>> decide)
    {
        if (row is null || !CanFulfil || IsBusy) return;
        string message;
        try
        {
            IsBusy = true;
            var outcome = await decide(_actor.ActingScope.TenantId, row.Id).ConfigureAwait(true);
            message = outcome switch
            {
                RedemptionDecisionOutcome.Done => $"{row.EmployeeName} — «{row.RewardName}» {doneText}.",
                RedemptionDecisionOutcome.AlreadyClosed => "Bu sorğu artıq başqası tərəfindən bağlanıb — siyahı yeniləndi.",
                _ => "Sorğu tapılmadı — siyahı yeniləndi.",
            };
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "REWARD_DECISION_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Qərar yazılmadı");
            return;
        }
        finally { IsBusy = false; }

        await LoadAsync().ConfigureAwait(true);
        StatusMessage = message;
    }
}

/// <summary>Növbə sətri — göstərilməyə hazır; «Təsdiqlə» yalnız gözləyən sorğuda, öz sorğusunda heç biri.</summary>
public sealed class RewardRequestQueueRow
{
    private readonly RedemptionQueueRow _row;
    private readonly Guid _viewerId;

    public RewardRequestQueueRow(RedemptionQueueRow row, Guid viewerId)
    {
        _row = row;
        _viewerId = viewerId;
    }

    public Guid Id => _row.Redemption.Id;
    public string EmployeeName => string.IsNullOrWhiteSpace(_row.EmployeeName) ? "—" : _row.EmployeeName;
    public string StoreName => _row.StoreName ?? "Filial yoxdur";
    public string RewardName => _row.Redemption.RewardName;
    public string PointsLabel => $"{_row.Redemption.PointsSpent} xal";
    public string DateLabel => _row.Redemption.CreatedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    public string StatusAz => _row.Redemption.Status.ToAzLabel();

    /// <summary>Öz sorğusu — domen qərarı onsuz da rədd edir; düymələr gizlədilir ki, səhv klik olmasın.</summary>
    public bool IsOwn => _row.Redemption.EmployeeId == _viewerId;

    public bool CanApprove => !IsOwn && _row.Redemption.Status == RedemptionStatus.Requested;
    public bool CanDecide => !IsOwn;
}
