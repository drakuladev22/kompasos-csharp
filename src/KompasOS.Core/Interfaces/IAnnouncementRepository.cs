using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Announcements;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC Faza 8 — <see cref="Announcement"/> repository portu.</summary>
public interface IAnnouncementRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<Announcement?> GetByIdAsync(Guid tenantId, Guid announcementId, CancellationToken ct = default);

    /// <summary>İşçinin görəcəyi aktiv elanlar (store-scoping + visibility pəncərəsi çağıran tərəfindən tətbiq olunur).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<Announcement>> ListActiveAsync(
        Guid tenantId, Guid? storeId, DateTimeOffset now, int visibilityDays,
        CancellationToken ct = default);

    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(Announcement announcement, CancellationToken ct = default);
}
