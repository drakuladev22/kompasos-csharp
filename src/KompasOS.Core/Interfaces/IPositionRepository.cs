using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC bölmə 3 / Faza 5 — <see cref="Position"/> aqreqatı üçün repository portu.
/// Custom rol yaratma və mövcud rollara flag verilməsi <c>can_manage_positions</c>
/// (Root/CEO) tələb edir; port özündə səlahiyyət yoxlamır — use case səviyyəsindədir.
/// <remarks>
/// <b>Wave 9 Batch B:</b> köhnə imzalar <see cref="ObsoleteAttribute"/>-dir — yeni çağırılar
/// <see cref="TenantScope"/> overload-una köçürülməlidir. <b>Sistem rolları</b>
/// (<c>tenant_id IS NULL</c>) hər tenant üçün oxunmalıdır — «7 defolt rol» müştərilər arasında
/// paylaşılır, ona görə tenant filter <c>tenant_id = @tenantId OR tenant_id IS NULL</c> olaraq qalır.
/// </remarks>
/// </summary>
public interface IPositionRepository
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<Position?> GetByIdAsync(Guid tenantId, Guid positionId, CancellationToken ct = default);

    Task<Position?> GetByIdAsync(TenantScope tenantScope, Guid positionId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetByIdAsync(tenantScope?.TenantId ?? Guid.Empty, positionId, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<Position?> GetByCodeAsync(Guid? tenantId, string code, CancellationToken ct = default);

    Task<Position?> GetByCodeAsync(TenantScope tenantScope, string code, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        Guid? tid = tenantScope is null || tenantScope.IsRoot ? null : tenantScope.TenantId;
        return GetByCodeAsync(tid, code, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<Position>> ListForTenantAsync(Guid tenantId, CancellationToken ct = default);

    Task<IReadOnlyList<Position>> ListForTenantAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListForTenantAsync(tenantScope?.TenantId ?? Guid.Empty, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    Task SaveAsync(Position position, CancellationToken ct = default);

    /// <summary>
    /// Tenant-scope-lu yazı: sistem rolu (<c>position.TenantId IS NULL</c>) yalnız Root scope
    /// altında yazıla bilər; tenant-specific rol scope ilə uyğun olmalıdır.
    /// </summary>
    Task SaveAsync(TenantScope tenantScope, Position position, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveAsync(position, ct);
#pragma warning restore CS0618
    }
}
