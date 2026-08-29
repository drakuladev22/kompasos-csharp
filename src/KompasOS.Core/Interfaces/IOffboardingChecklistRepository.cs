using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Offboarding;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC v2 Faza 3.4 — <see cref="EmployeeOffboardingChecklist"/> repository portu.</summary>
public interface IOffboardingChecklistRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<EmployeeOffboardingChecklist?> GetByIdAsync(Guid tenantId, Guid checklistId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<EmployeeOffboardingChecklist?> FindOpenForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(EmployeeOffboardingChecklist checklist, CancellationToken ct = default);
}
