using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Rewards;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// Hədiyyə sorğusu — işçi xalını hədiyyəyə dəyişir, hədiyyə ilə məşğul olan şəxs onu icra edir.
///
/// <para>
/// <b>Axın (sahibin təsviri 2026-09-28):</b> işçi proqramdan hədiyyəni seçir → xal BLOKLANIR və
/// sorğu «Gözləyir» olur → <c>can_fulfil_rewards</c> sahiblərinə (defolt CEO; Root başqasına
/// verə bilər) bildiriş düşür → icraçı «Göndərildi» deyəndə işçi bunu görür. İstəsə əvvəlcə
/// «Təsdiqlə» (hazırlanır) deyə bilər; rədd etsə səbəb məcburidir və xal işçiyə qayıdır.
/// </para>
///
/// <para>
/// <b>İşçi öz sorğusu üçün icazə flag-i tələb etmir:</b> xal onun özünündür (Python
/// <c>request_reward</c> da flag yoxlamır). Kimlik yalnız aktorun ÖZÜDÜR — bu use-case başqa
/// işçinin adından sorğu yaratmağa yol vermir, çünki <c>employeeId</c> həmişə daxil olmuş aktordur.
/// </para>
///
/// <para>
/// <b>Balans yoxlaması repozitoriyanın ATOMİK yazısındadır</b>
/// (<see cref="IRewardRedemptionRepository.TryInsertAsync"/>), burada deyil: «balansı oxu →
/// sonra yaz» iki paralel klikdə eyni xalı iki hədiyyəyə xərcləməyə imkan verərdi.
/// </para>
/// </summary>
public sealed class RewardRedemptionUseCase
{
    /// <summary>İşçinin görəcəyi son sorğu sayı — ekran həddi (kartda uzun tarixçə yeri yoxdur).</summary>
    private const int OwnRequestsShown = 20;

    /// <summary>İcraçı növbəsinin ekran həddi — açıq sorğular adətən bir neçədir; hədd sorğunun sərhədidir.</summary>
    private const int QueueShown = 200;

    private readonly IRewardCatalogRepository _catalog;
    private readonly IRewardRedemptionRepository _redemptions;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;
    private readonly IDomainEventDispatcher _events;

    public RewardRedemptionUseCase(
        IRewardCatalogRepository catalog, IRewardRedemptionRepository redemptions,
        IPermissionService permissions, IServerClock clock, IAuditLog audit, IDomainEventDispatcher events)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _redemptions = redemptions ?? throw new ArgumentNullException(nameof(redemptions));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    // ───────────────────────────── işçi ─────────────────────────────

    /// <summary>İşçinin öz görünüşü: indi xərcləyə biləcəyi xal, istənilə bilən hədiyyələr, öz sorğuları.</summary>
    public async Task<MyRewardsView> GetMyRewardsAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        var available = await _redemptions.AvailablePointsAsync(scope, employeeId, ct).ConfigureAwait(false);
        var catalog = await _catalog.ListAsync(scope, includeInactive: false, ct).ConfigureAwait(false);
        var mine = await _redemptions.ListForEmployeeAsync(scope, employeeId, OwnRequestsShown, ct).ConfigureAwait(false);

        // Stoku bitmiş hədiyyə siyahıda QALMIR — seçilə bilməyən sətir işçini aldadardı.
        var offer = catalog.Where(r => r.IsAvailable).OrderBy(r => r.CostPoints).ThenBy(r => r.Name).ToList();
        return new MyRewardsView(available, offer, mine);
    }

    public async Task<RedemptionRequestResult> RequestAsync(
        Guid tenantId, Guid employeeId, Guid rewardId, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        var reward = await _catalog.GetAsync(scope, rewardId, ct).ConfigureAwait(false);
        if (reward is null || reward.TenantId != tenantId || !reward.IsAvailable)
            return new RedemptionRequestResult(RedemptionRequestOutcome.Unavailable, null);

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var redemption = RewardRedemption.Request(Guid.NewGuid(), reward, employeeId, now);

        var outcome = await _redemptions.TryInsertAsync(scope, redemption, ct).ConfigureAwait(false);
        if (outcome != RedemptionInsertOutcome.Inserted)
        {
            // Yazılmayan sorğunun hadisəsi yayılmamalıdır — icraçıya mövcud olmayan sorğu barədə
            // bildiriş getməsin.
            redemption.DiscardEvents();
            await _audit.WriteAsync("reward.request.refused", employeeId, scope, reward.Id,
                outcome == RedemptionInsertOutcome.InsufficientPoints ? "xal çatmır" : "stok bitib / passiv", ct)
                .ConfigureAwait(false);
            return new RedemptionRequestResult(
                outcome == RedemptionInsertOutcome.InsufficientPoints
                    ? RedemptionRequestOutcome.InsufficientPoints
                    : RedemptionRequestOutcome.Unavailable,
                null);
        }

        var events = redemption.CollectEvents();
        await _audit.WriteAsync("reward.requested", employeeId, scope, redemption.Id,
            $"{redemption.RewardName} · {redemption.PointsSpent} xal", ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(events, ct).ConfigureAwait(false);
        return new RedemptionRequestResult(RedemptionRequestOutcome.Requested, redemption);
    }

    // ───────────────────────────── icraçı ─────────────────────────────

    /// <summary>Açıq sorğular (gözləyən + hazırlanan). Mağaza səviyyəli icraçı yalnız öz filialını görür.</summary>
    public async Task<IReadOnlyList<RedemptionQueueRow>> ListQueueAsync(
        Guid tenantId, Guid actorId, StoreScope actorStoreScope, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actorStoreScope);
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, "reward.queue", ct).ConfigureAwait(false);

        var rows = await _redemptions.ListOpenAsync(scope, QueueShown, ct).ConfigureAwait(false);
        if (actorStoreScope.Category == StoreScopeCategory.AllStores) return rows;
        return rows.Where(r => r.StoreId is { } s && actorStoreScope.CoversStore(s)).ToList();
    }

    public Task<RedemptionDecisionOutcome> ApproveAsync(
        Guid tenantId, Guid actorId, StoreScope actorStoreScope, Guid redemptionId, CancellationToken ct = default)
        => DecideAsync(tenantId, actorId, actorStoreScope, redemptionId, "reward.approved",
            (r, now) => r.Approve(actorId, now), ct);

    public Task<RedemptionDecisionOutcome> FulfilAsync(
        Guid tenantId, Guid actorId, StoreScope actorStoreScope, Guid redemptionId, CancellationToken ct = default)
        => DecideAsync(tenantId, actorId, actorStoreScope, redemptionId, "reward.fulfilled",
            (r, now) => r.Fulfil(actorId, now), ct);

    public Task<RedemptionDecisionOutcome> RejectAsync(
        Guid tenantId, Guid actorId, StoreScope actorStoreScope, Guid redemptionId, string reason,
        CancellationToken ct = default)
        => DecideAsync(tenantId, actorId, actorStoreScope, redemptionId, "reward.rejected",
            (r, now) => r.Reject(actorId, now, reason), ct);

    private async Task<RedemptionDecisionOutcome> DecideAsync(
        Guid tenantId, Guid actorId, StoreScope actorStoreScope, Guid redemptionId, string auditAction,
        Action<RewardRedemption, DateTimeOffset> transition, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actorStoreScope);
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, auditAction, ct).ConfigureAwait(false);

        var row = await _redemptions.GetAsync(scope, redemptionId, ct).ConfigureAwait(false);
        if (row is null || row.Redemption.TenantId != tenantId) return RedemptionDecisionOutcome.NotFound;

        // Filial sərhədi BAZADAKI faktla yoxlanır. Filialı olmayan işçinin sorğusu yalnız
        // şəbəkə səviyyəli icraçıya açıqdır (fail-closed).
        if (actorStoreScope.Category != StoreScopeCategory.AllStores)
        {
            if (row.StoreId is not { } store)
                throw new StoreScopeViolationException(actorStoreScope, Guid.Empty, auditAction);
            actorStoreScope.Assert(store, auditAction);
        }

        var redemption = row.Redemption;
        var previous = redemption.Status;
        if (previous is RedemptionStatus.Rejected or RedemptionStatus.Fulfilled)
            return RedemptionDecisionOutcome.AlreadyClosed;

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        // Öz sorğusu, qısa rədd səbəbi, yanlış keçid — aqreqat istisna atır, heç nə yazılmır.
        transition(redemption, now);

        if (!await _redemptions.TryMarkDecidedAsync(scope, redemption, previous, ct).ConfigureAwait(false))
        {
            // Başqa icraçı qabaqladı — onun qərarı qüvvədədir, bizim hadisə yayılmır.
            redemption.DiscardEvents();
            return RedemptionDecisionOutcome.AlreadyClosed;
        }

        var events = redemption.CollectEvents();
        await _audit.WriteAsync(auditAction, actorId, scope, redemption.Id,
            redemption.DecisionNote is { } note
                ? $"{redemption.RewardName} · {redemption.PointsSpent} xal · {note}"
                : $"{redemption.RewardName} · {redemption.PointsSpent} xal", ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(events, ct).ConfigureAwait(false);
        return RedemptionDecisionOutcome.Done;
    }

    private async Task RequireAsync(TenantScope scope, Guid actorId, string auditKey, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(scope, actorId, Permission.CanFulfilRewards, ct).ConfigureAwait(false))
            return;
        await _audit.WriteAsync($"{auditKey}.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException("Hədiyyə sorğularını icra etmək səlahiyyətiniz yoxdur.");
    }
}

/// <param name="AvailablePoints">İndi xərclənə bilən xal (qazanılan − bloklanan).</param>
/// <param name="Offer">İstənilə bilən hədiyyələr — ucuzdan bahaya.</param>
/// <param name="Requests">İşçinin son sorğuları — ən yenisi əvvəl.</param>
public sealed record MyRewardsView(
    int AvailablePoints, IReadOnlyList<Reward> Offer, IReadOnlyList<RewardRedemption> Requests);

public enum RedemptionRequestOutcome
{
    Requested,

    /// <summary>Xal çatmır (başqa sorğu eyni xalı artıq bloklamış ola bilər).</summary>
    InsufficientPoints,

    /// <summary>Hədiyyə tapılmadı, passivdir və ya stoku bitib.</summary>
    Unavailable,
}

public sealed record RedemptionRequestResult(RedemptionRequestOutcome Outcome, RewardRedemption? Redemption);

public enum RedemptionDecisionOutcome
{
    Done,

    /// <summary>Sorğu artıq bağlanıb və ya başqa icraçı eyni anda qərar verdi.</summary>
    AlreadyClosed,

    NotFound,
}
