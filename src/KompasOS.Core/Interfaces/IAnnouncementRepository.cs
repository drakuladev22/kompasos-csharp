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

    /// <summary>
    /// İdarəetmə ekranının siyahısı — AKTİV və GERİ ÇƏKİLMİŞ elanların hamısı.
    /// <para>
    /// <see cref="ListActiveAsync"/>-dən fərqi qəsdəndir: işçi ekranı yalnız görünən elanı
    /// oxuyur, müəllif isə geri çəkdiyini də görməlidir — fiziki DELETE olmadığı üçün
    /// «yoxa çıxdı» görüntüsü yaranmamalıdır (audit izi).
    /// </para>
    /// </summary>
    Task<IReadOnlyList<Announcement>> ListForManagementAsync(
        Guid tenantId, int limit, CancellationToken ct = default);

    /// <summary>
    /// <c>starts_on</c>/<c>ends_on</c> sütunları bazada varmı
    /// (<c>installer/migrations/002-announcement-date-range.sql</c> icra edilibmi).
    /// <para>
    /// <b>Niyə port sualı, konfiqurasiya bayrağı deyil:</b> miqrasiyanı istifadəçi ÖZ
    /// vaxtında icra edir — cavabın yeganə etibarlı mənbəyi bazanın özüdür. Bayraq əl ilə
    /// saxlanılsaydı, miqrasiyadan sonra da «yoxdur» qalıb funksiyanı sükutla bağlayardı.
    /// </para>
    /// </summary>
    Task<bool> SupportsDateRangeAsync(CancellationToken ct = default);
}
