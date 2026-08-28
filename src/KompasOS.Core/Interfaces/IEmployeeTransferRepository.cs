using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Employees;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC v2 Faza 3.3 — <see cref="EmployeeTransferRequest"/> repository portu.</summary>
public interface IEmployeeTransferRepository
{
    Task<EmployeeTransferRequest?> GetByIdAsync(Guid tenantId, Guid requestId, CancellationToken ct = default);
    Task<EmployeeTransferRequest?> FindOpenForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);
    Task SaveAsync(EmployeeTransferRequest request, CancellationToken ct = default);
}
