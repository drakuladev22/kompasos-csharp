using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Vendor;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC bölmə 8 — MƏRKƏZI Vendor DB üzərində tenant subscription və kill-switch əmrlərinin
/// yazma/oxu portu. Bu repository MÜŞTƏRI tenant DB-sinə DEYIL, ayrı vendor DB-sinə bağlanır
/// (Infrastructure impl-i mTLS ilə).
/// </summary>
public interface IVendorSubscriptionRepository
{
    Task<IReadOnlyList<TenantSubscription>> ListAllAsync(CancellationToken ct = default);
    Task<TenantSubscription?> GetAsync(Guid tenantId, CancellationToken ct = default);
    Task SaveAsync(TenantSubscription subscription, CancellationToken ct = default);

    Task<KillSwitchOrder?> GetKillSwitchOrderAsync(Guid orderId, CancellationToken ct = default);
    Task SaveKillSwitchOrderAsync(KillSwitchOrder order, CancellationToken ct = default);

    Task SaveUpdateBroadcastAsync(UpdateBroadcast broadcast, CancellationToken ct = default);
}
