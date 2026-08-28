using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.FieldReports;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC Faza 3 — <see cref="FieldReport"/> repository portu.</summary>
public interface IFieldReportRepository
{
    Task<FieldReport?> GetByIdAsync(Guid tenantId, Guid reportId, CancellationToken ct = default);
    Task SaveAsync(FieldReport report, CancellationToken ct = default);
}
