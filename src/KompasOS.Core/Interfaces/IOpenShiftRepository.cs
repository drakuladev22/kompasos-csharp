using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.OpenShifts;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 6 — <see cref="OpenShiftPosting"/> repository portu.
/// <para>
/// <b><see cref="TryClaimAsync"/> «ilk basan qazanır» yarışının həqiqi qapağı:</b>
/// şərti UPDATE + rowcount ilə iki paralel sorğu eyni elanı tuta bilməsin
/// (Python <c>uq_open_shift_one_open_per_slot</c> + status keçid trigger-i).
/// </para>
/// </summary>
public interface IOpenShiftRepository
{
    Task<OpenShiftPosting?> GetByIdAsync(Guid tenantId, Guid postingId, CancellationToken ct = default);

    /// <summary>Verilmiş slot üçün mövcud AÇIQ elan varmı (<c>uq_open_shift_one_open_per_slot</c>).</summary>
    Task<OpenShiftPosting?> FindOpenBySlotAsync(
        Guid tenantId, OpenShiftSlot slot, CancellationToken ct = default);

    /// <summary>Bazardakı bütün açıq elanları göstərilən tarixdən başlayaraq.</summary>
    Task<IReadOnlyList<OpenShiftPosting>> ListOpenAsync(
        Guid tenantId, IReadOnlyCollection<Guid> storeIds, DateOnly fromDate, CancellationToken ct = default);

    /// <summary>Şərti UPDATE ilə tutma — yalnız hələ Open olan sətir üçün. Yarış qalibi.</summary>
    Task<bool> TryClaimAsync(
        Guid tenantId, Guid postingId, Guid employeeId, DateTimeOffset claimedAt, CancellationToken ct = default);

    Task SaveAsync(OpenShiftPosting posting, CancellationToken ct = default);

    /// <summary>Tarixi keçmiş açıq elanları planlaşdırılmış işlə tapır.</summary>
    Task<IReadOnlyList<OpenShiftPosting>> ListExpiredOpenAsync(
        Guid tenantId, DateTimeOffset now, CancellationToken ct = default);
}
