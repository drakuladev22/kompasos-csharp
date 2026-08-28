using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Employees;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC bölmə 3 / Faza 5 — <see cref="Position"/> aqreqatı üçün repository portu.
/// Custom rol yaratma və mövcud rollara flag verilməsi <c>can_manage_positions</c>
/// (Root/CEO) tələb edir; port özündə səlahiyyət yoxlamır — use case səviyyəsindədir.
/// </summary>
public interface IPositionRepository
{
    Task<Position?> GetByIdAsync(Guid tenantId, Guid positionId, CancellationToken ct = default);
    Task<Position?> GetByCodeAsync(Guid? tenantId, string code, CancellationToken ct = default);
    Task<IReadOnlyList<Position>> ListForTenantAsync(Guid tenantId, CancellationToken ct = default);
    Task SaveAsync(Position position, CancellationToken ct = default);
}
