using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.SalesPoints;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC bölmə 6 — <see cref="PointsEntry"/> repository portu.</summary>
public interface IPointsEntryRepository
{
    Task<PointsEntry?> GetByIdAsync(Guid tenantId, Guid entryId, CancellationToken ct = default);
    Task SaveAsync(PointsEntry entry, CancellationToken ct = default);
}
