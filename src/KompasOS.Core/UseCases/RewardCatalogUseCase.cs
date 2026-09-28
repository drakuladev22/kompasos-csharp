using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Rewards;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// Hədiyyə kataloqunun idarəsi — əlavə et, qiymət/stok dəyiş, passivləşdir.
///
/// <para>
/// <b>Kim:</b> <c>can_manage_rewards</c> (sahibin qərarı 2026-09-28: «hədiyyə əlavə etmək üçün
/// Root parametri olsun, Root təyin edə bilsin kim əlavə etsin, kim yox»). Flag defolt olaraq
/// CEO-dadır; Root onu vəzifə matrisində istənilən rola açıb-bağlayır
/// (<see cref="PermissionCatalog.IsAdjustableOnSystemRoles"/>) və ya fərdi override ilə verir.
/// Bu, <c>system_limits</c> parametri deyil, çünki «kim» sualının sistemdəki yeganə cavabı
/// icazə flag-idir — ayrıca «rol siyahısı» parametri ikinci, flag-lə ziddiyyətə düşə bilən
/// həqiqət mənbəyi olardı.
/// </para>
///
/// <para>
/// <b>Silmə YOXDUR, passivləşdirmə var:</b> keçmiş sorğular kataloq sətrinə FK ilə bağlıdır.
/// Passiv hədiyyə işçinin seçim siyahısında görünmür, lakin gözləyən sorğular normal qərar alır.
/// </para>
/// </summary>
public sealed class RewardCatalogUseCase
{
    private readonly IRewardCatalogRepository _catalog;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public RewardCatalogUseCase(
        IRewardCatalogRepository catalog, IPermissionService permissions, IServerClock clock, IAuditLog audit)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
    }

    /// <summary>İdarəetmə siyahısı — passivlər də daxil.</summary>
    public async Task<IReadOnlyList<Reward>> ListAsync(Guid tenantId, Guid actorId, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, "reward.list", ct).ConfigureAwait(false);
        return await _catalog.ListAsync(scope, includeInactive: true, ct).ConfigureAwait(false);
    }

    public async Task<Reward> CreateAsync(
        Guid tenantId, Guid actorId, string name, int costPoints, int? stock, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, "reward.create", ct).ConfigureAwait(false);
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);

        // Ad/qiymət/stok qaydası aqreqatdadır — istisna olduğu kimi çağırana çatır.
        var reward = new Reward(Guid.NewGuid(), tenantId, name, costPoints, stock, isActive: true, now);
        await _catalog.SaveAsync(scope, reward, ct).ConfigureAwait(false);
        await _audit.WriteAsync("reward.created", actorId, scope, reward.Id, Describe(reward), ct).ConfigureAwait(false);
        return reward;
    }

    public async Task<Reward> UpdateAsync(
        Guid tenantId, Guid actorId, Guid rewardId, string name, int costPoints, int? stock,
        CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, "reward.update", ct).ConfigureAwait(false);
        var reward = await LoadAsync(scope, tenantId, rewardId, ct).ConfigureAwait(false);

        var before = Describe(reward);
        reward.Change(name, costPoints, stock);
        await _catalog.SaveAsync(scope, reward, ct).ConfigureAwait(false);
        // Əvvəl → sonra: qiymət qaldırılanda gözləyən sorğunun niyə köhnə qiymətlə durduğu
        // sualının cavabı jurnalda olmalıdır (sorğu öz qiymətini daşıyır — points_spent).
        await _audit.WriteAsync("reward.updated", actorId, scope, reward.Id,
            $"{before} → {Describe(reward)}", ct).ConfigureAwait(false);
        return reward;
    }

    public async Task<Reward> SetActiveAsync(
        Guid tenantId, Guid actorId, Guid rewardId, bool active, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, active ? "reward.activate" : "reward.deactivate", ct).ConfigureAwait(false);
        var reward = await LoadAsync(scope, tenantId, rewardId, ct).ConfigureAwait(false);
        if (reward.IsActive == active) return reward;

        reward.SetActive(active);
        await _catalog.SaveAsync(scope, reward, ct).ConfigureAwait(false);
        await _audit.WriteAsync(active ? "reward.activated" : "reward.deactivated", actorId, scope,
            reward.Id, Describe(reward), ct).ConfigureAwait(false);
        return reward;
    }

    /// <summary>Jurnal mətni — ad, qiymət, stok (dəyişməz jurnalda sətir sonradan da eyni şeyi deməlidir).</summary>
    internal static string Describe(Reward r)
        => string.Create(CultureInfo.InvariantCulture,
            $"{r.Name} · {r.CostPoints} xal · stok {(r.Stock is { } s ? s.ToString(CultureInfo.InvariantCulture) : "hədsiz")}");

    private async Task<Reward> LoadAsync(TenantScope scope, Guid tenantId, Guid rewardId, CancellationToken ct)
    {
        var reward = await _catalog.GetAsync(scope, rewardId, ct).ConfigureAwait(false);
        if (reward is null || reward.TenantId != tenantId)
            throw new InvalidOperationException("Hədiyyə tapılmadı — siyahını yeniləyin.");
        return reward;
    }

    private async Task RequireAsync(TenantScope scope, Guid actorId, string auditKey, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(scope, actorId, Permission.CanManageRewards, ct).ConfigureAwait(false))
            return;
        await _audit.WriteAsync($"{auditKey}.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException("Hədiyyə kataloqunu idarə etmək səlahiyyətiniz yoxdur.");
    }
}
