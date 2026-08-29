using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Employees;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC v2 Faza 3.3 — <see cref="EmployeeTransferRequest"/> repository portu.</summary>
public interface IEmployeeTransferRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<EmployeeTransferRequest?> GetByIdAsync(Guid tenantId, Guid requestId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<EmployeeTransferRequest?> FindOpenForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(EmployeeTransferRequest request, CancellationToken ct = default);
}
