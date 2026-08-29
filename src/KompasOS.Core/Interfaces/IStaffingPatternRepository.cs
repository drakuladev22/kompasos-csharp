using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Staffing;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC v2 Faza 6 — Python <c>StaffingPatternRepository</c> köçürməsi.
/// Törəmə məlumatın oxu/yazı portu; audit yazmır (bax modul başlığı).
/// <remarks>
/// <b>Wave 9 Batch B:</b> köhnə imzalar <see cref="ObsoleteAttribute"/>-dir — çağırılar
/// <see cref="TenantScope"/> overload-una köçürülməlidir (SEC-008).
/// </remarks>
/// </summary>
public interface IStaffingPatternRepository
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    Task SaveAsync(StaffingPatternSuggestion suggestion, CancellationToken ct = default);

    Task SaveAsync(TenantScope tenantScope, StaffingPatternSuggestion suggestion, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveAsync(suggestion, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<StaffingPatternSuggestion>> ListForStoreAsync(Guid tenantId, Guid storeId, CancellationToken ct = default);

    Task<IReadOnlyList<StaffingPatternSuggestion>> ListForStoreAsync(TenantScope tenantScope, Guid storeId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListForStoreAsync(tenantScope?.TenantId ?? Guid.Empty, storeId, ct);
#pragma warning restore CS0618
    }
}

/// <summary>
/// <c>attendance_records</c>-dan bir mağazanın verilmiş aralıqda gün-gün işçi sayını oxuyur.
/// Müşahidə olmayan gün siyahıda YOXDUR — «məlumat yoxdur» «0 nəfər» ilə eyni deyil.
/// </summary>
public interface IStaffingHistoryProvider
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<StoreDayHeadcount>> HeadcountByDayAsync(
        Guid tenantId, Guid storeId, DateOnly since, DateOnly until, CancellationToken ct = default);

    Task<IReadOnlyList<StoreDayHeadcount>> HeadcountByDayAsync(
        TenantScope tenantScope, Guid storeId, DateOnly since, DateOnly until, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return HeadcountByDayAsync(tenantScope?.TenantId ?? Guid.Empty, storeId, since, until, ct);
#pragma warning restore CS0618
    }
}
