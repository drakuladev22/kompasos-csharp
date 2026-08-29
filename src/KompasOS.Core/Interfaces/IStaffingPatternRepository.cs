using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Staffing;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC v2 Faza 6 — Python <c>StaffingPatternRepository</c> köçürməsi.
/// Törəmə məlumatın oxu/yazı portu; audit yazmır (bax modul başlığı).
/// </summary>
public interface IStaffingPatternRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(StaffingPatternSuggestion suggestion, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<StaffingPatternSuggestion>> ListForStoreAsync(Guid tenantId, Guid storeId, CancellationToken ct = default);
}

/// <summary>
/// <c>attendance_records</c>-dan bir mağazanın verilmiş aralıqda gün-gün işçi sayını oxuyur.
/// Müşahidə olmayan gün siyahıda YOXDUR — «məlumat yoxdur» «0 nəfər» ilə eyni deyil.
/// </summary>
public interface IStaffingHistoryProvider
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<StoreDayHeadcount>> HeadcountByDayAsync(
        Guid tenantId, Guid storeId, DateOnly since, DateOnly until, CancellationToken ct = default);
}
