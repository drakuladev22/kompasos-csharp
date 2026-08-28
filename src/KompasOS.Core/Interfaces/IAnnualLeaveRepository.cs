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
    Task<AnnualLeaveRequest?> GetByIdAsync(Guid tenantId, Guid requestId, CancellationToken ct = default);

    /// <summary>İşçinin verilmiş tarix aralığında ÜST-ÜSTƏ DÜŞƏN təsdiqlənmiş məzuniyyəti varmı.</summary>
    Task<AnnualLeaveRequest?> FindOverlappingApprovedAsync(
        Guid tenantId, Guid employeeId, DateOnly startDate, DateOnly endDate, CancellationToken ct = default);

    Task SaveAsync(AnnualLeaveRequest request, CancellationToken ct = default);

    /// <summary>Balansdan gün çıxarır — şərti UPDATE ilə yarış həll olunur.
    /// Balans kifayət etmirsə <c>false</c> qaytarır (sətir dəyişmir).</summary>
    Task<bool> ConsumeBalanceAsync(Guid tenantId, Guid employeeId, int year, decimal days, CancellationToken ct = default);

    /// <summary>Balansa gün qaytarır (ləğv / erkən qayıdış).</summary>
    Task RestoreBalanceAsync(Guid tenantId, Guid employeeId, int year, decimal days, CancellationToken ct = default);
}
