using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Leaves;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// <see cref="LeaveRequest"/> aqreqatı üçün repository portu (SPEC bölmə 4).
/// <para>
/// <b>Sətir-kilidli oxu (<see cref="GetOpenForEmployeeForUpdateAsync"/>):</b> SEC-003 yarış halına
/// qarşı. Repo dəstəkləmirsə <see cref="GetOpenForEmployeeAsync"/>-a düşə bilər — oxu-yazı
/// pəncərəsi bağlanmır (davranış Python porta uyğundur).
/// </para>
/// </summary>
public interface ILeaveRequestRepository
{
    /// <summary>Bir işçinin AÇIQ (Outside/PendingReturnVerification/TimeoutEscalated) icazəsi.
    /// Tapılmasa <c>null</c>. STEP 1-in təkrarlanmasını bloklamaq üçün istifadə olunur.</summary>
    Task<LeaveRequest?> GetOpenForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);

    /// <summary>Sətir-kilidli variant — STEP 2/3 axını üçün.</summary>
    Task<LeaveRequest?> GetOpenForEmployeeForUpdateAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);

    /// <summary>Icazəni ID-yə görə tap (STEP 3 üçün).</summary>
    Task<LeaveRequest?> GetByIdAsync(Guid tenantId, Guid leaveRequestId, CancellationToken ct = default);

    /// <summary>Kamera operatoruna görünən 🟡 sətirlər (mağaza siyahısına görə).</summary>
    Task<IReadOnlyList<LeaveRequest>> ListPendingVerificationAsync(
        Guid tenantId, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default);

    Task SaveAsync(LeaveRequest request, CancellationToken ct = default);
}
