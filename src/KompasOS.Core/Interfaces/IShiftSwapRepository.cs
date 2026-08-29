using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Shifts;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC bölmə 3 — <see cref="ShiftSwapRequest"/> repository portu.</summary>
public interface IShiftSwapRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<ShiftSwapRequest?> GetByIdAsync(Guid tenantId, Guid requestId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(ShiftSwapRequest request, CancellationToken ct = default);
}
