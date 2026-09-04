using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Shifts;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC bölmə 3 — <see cref="ShiftSwapRequest"/> repository portu.</summary>
public interface IShiftSwapRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<ShiftSwapRequest?> GetByIdAsync(Guid tenantId, Guid requestId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(ShiftSwapRequest request, CancellationToken ct = default);

    /// <summary>
    /// <see cref="Domain.Auth.Permission.CanApproveShiftSwap"/> sahibinin təsdiq növbəsi —
    /// yalnız <see cref="SwapStatus.PendingApproval"/> sətirlər.
    /// </summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<ShiftSwapRequest>> ListPendingAsync(
        Guid tenantId, Guid? storeId = null, CancellationToken ct = default);

    /// <summary>
    /// İşçinin sorğu tarixçəsi. <paramref name="limit"/> MƏCBURİDİR və defolt dəyəri YOXDUR:
    /// əvvəl repozitoriyanın gizli <c>limit = 50</c> defoltu qüvvədə idi, ona görə 50-dən çox
    /// sorğusu olan işçi qalanını heç bir yolla görə bilmirdi və bunun bir limitdən
    /// qaynaqlandığını da bilmirdi. İndi mənbə ROOT parametridir
    /// (<c>SHIFT_SWAP_HISTORY_PAGE_SIZE</c>) və defoltun olmaması növbəti çağıranın onu
    /// unutmasının qarşısını alır.
    /// </summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<ShiftSwapRequest>> ListForEmployeeAsync(
        Guid tenantId, Guid employeeId, int limit, CancellationToken ct = default);

    /// <summary>Eyni günə İKİNCİ açıq sorğunun qarşısını almaq üçün. Yoxdursa <c>null</c>.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<ShiftSwapRequest?> FindOpenForDateAsync(
        Guid tenantId, Guid employeeId, DateOnly targetDate, CancellationToken ct = default);
}
