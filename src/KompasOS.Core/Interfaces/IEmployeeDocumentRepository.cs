using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Employees;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 7 — <see cref="EmployeeDocument"/> aqreqatı üçün repository portu.
/// <para>
/// <b>Bloklayıcı sənəd oxusu ayrılıb:</b> <see cref="ListBlockingForEmployeeAsync"/>
/// yalnız <c>is_active=TRUE AND is_blocking=TRUE</c> sətrləri qaytarır —
/// <c>idx_employee_documents_blocking</c> indeksinin oxu tərəfi.
/// </para>
/// </summary>
public interface IEmployeeDocumentRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<EmployeeDocument?> GetByIdAsync(Guid tenantId, Guid documentId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<EmployeeDocument>> ListForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<EmployeeDocument>> ListBlockingForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<EmployeeDocument>> ListExpiringAsync(Guid tenantId, DateOnly asOf, int windowDays, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(EmployeeDocument document, CancellationToken ct = default);
}
