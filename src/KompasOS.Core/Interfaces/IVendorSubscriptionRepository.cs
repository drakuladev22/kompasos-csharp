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
    /// <remarks>Batch B refactor: TenantScope parametrini məcburi qəbul edəcək. Master/Vendor əməliyyatları üçün TenantScope.Root ötürülür.</remarks>
    Task<IReadOnlyList<TenantSubscription>> ListAllAsync(CancellationToken ct = default);
    /// <remarks>Batch B refactor: TenantScope parametrini məcburi qəbul edəcək. Master/Vendor əməliyyatları üçün TenantScope.Root ötürülür.</remarks>
    Task<TenantSubscription?> GetAsync(Guid tenantId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: TenantScope parametrini məcburi qəbul edəcək. Master/Vendor əməliyyatları üçün TenantScope.Root ötürülür.</remarks>
    Task SaveAsync(TenantSubscription subscription, CancellationToken ct = default);

    /// <remarks>Batch B refactor: TenantScope parametrini məcburi qəbul edəcək. Master/Vendor əməliyyatları üçün TenantScope.Root ötürülür.</remarks>
    Task<KillSwitchOrder?> GetKillSwitchOrderAsync(Guid orderId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: TenantScope parametrini məcburi qəbul edəcək. Master/Vendor əməliyyatları üçün TenantScope.Root ötürülür.</remarks>
    Task SaveKillSwitchOrderAsync(KillSwitchOrder order, CancellationToken ct = default);

    /// <remarks>Batch B refactor: TenantScope parametrini məcburi qəbul edəcək. Master/Vendor əməliyyatları üçün TenantScope.Root ötürülür.</remarks>
    Task SaveUpdateBroadcastAsync(UpdateBroadcast broadcast, CancellationToken ct = default);
}
