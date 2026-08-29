using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.AnnualLeave;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 4 — <see cref="AnnualLeaveRequest"/> repository portu.
/// <para>
/// <b>Balans ayrıca yol</b> (<see cref="ConsumeBalanceAsync"/>): şərti UPDATE + rowcount ilə
/// yarış həll olunur — iki paralel təsdiq eyni balansı «kifayətdir» deyə bilməsin
/// (Python-dakı <c>open_shift_repository.claim</c> naxışı).
/// </para>
/// </summary>
public interface IAnnualLeaveRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<AnnualLeaveRequest?> GetByIdAsync(Guid tenantId, Guid requestId, CancellationToken ct = default);

    /// <summary>İşçinin verilmiş tarix aralığında ÜST-ÜSTƏ DÜŞƏN təsdiqlənmiş məzuniyyəti varmı.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<AnnualLeaveRequest?> FindOverlappingApprovedAsync(
        Guid tenantId, Guid employeeId, DateOnly startDate, DateOnly endDate, CancellationToken ct = default);

    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(AnnualLeaveRequest request, CancellationToken ct = default);

    /// <summary>Balansdan gün çıxarır — şərti UPDATE ilə yarış həll olunur.
    /// Balans kifayət etmirsə <c>false</c> qaytarır (sətir dəyişmir).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<bool> ConsumeBalanceAsync(Guid tenantId, Guid employeeId, int year, decimal days, CancellationToken ct = default);

    /// <summary>Balansa gün qaytarır (ləğv / erkən qayıdış).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task RestoreBalanceAsync(Guid tenantId, Guid employeeId, int year, decimal days, CancellationToken ct = default);
}
