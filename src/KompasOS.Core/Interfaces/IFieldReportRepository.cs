using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.FieldReports;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC Faza 3 — <see cref="FieldReport"/> repository portu.</summary>
public interface IFieldReportRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<FieldReport?> GetByIdAsync(Guid tenantId, Guid reportId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(FieldReport report, CancellationToken ct = default);
}
