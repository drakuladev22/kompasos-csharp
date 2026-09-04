using System;
using System.Threading;
using System.Collections.Generic;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.SalesPoints;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC bölmə 6 — <see cref="PointsEntry"/> repository portu.</summary>
public interface IPointsEntryRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<PointsEntry?> GetByIdAsync(Guid tenantId, Guid entryId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(PointsEntry entry, CancellationToken ct = default);

    /// <summary>
    /// Kiosk «Xal Balansım» kartının ÜÇ rəqəmi — TƏK aqreqat sorğu
    /// (Python <c>screen_data.points_balance_summary</c> + <c>_next_reward_gap</c>).
    /// <para>
    /// <b>Niyə cəm PORTDADIR, siyahı üzərində LINQ deyil:</b> balans bir dövrün BÜTÜN
    /// <c>points_ledger</c> sətirlərinin cəmidir — onları şəbəkədən keçirmək satıcı üçün
    /// minlərlə sətir demək olardı. Cəm SQL-də hesablanır; kart üçün BİR sorğu gedir (N+1 yox).
    /// </para>
    /// <para>
    /// <b>Vaxt sərhədləri PARAMETRDİR, repozitoriya <c>now()</c> ÇAĞIRMIR:</b> dövr başlanğıcı
    /// (<see cref="PointsPeriod.Containing"/>) və ay başlanğıcı çağıran tərəfdən SERVER vaxtı ilə
    /// hesablanır (CLAUDE.md §4 — lokal saat istifadə olunmur). Ay SONU ayrıca parametr DEYİL:
    /// adapter onu <paramref name="monthStart"/>-dan törədir ki, iki sərhəd arasında uyğunsuzluq
    /// struktur olaraq mümkün olmasın.
    /// </para>
    /// <para>
    /// <b>Default impl QƏSDƏN <see cref="NotSupportedException"/> atır</b>, sıfır dolu
    /// <see cref="PointsCardSummary.Empty"/> QAYTARMIR: «0 xal» işçi üçün «heç nə qazanmamısan»
    /// deməkdir və qazanılmış xalın itdiyi təəssüratı yaradır. Naxış qaynağı:
    /// <see cref="IFineRepository.ListVisibleForEmployeeAsync"/>.
    /// </para>
    /// </summary>
    /// <param name="periodStart">Cari 6 aylıq dövrün başlanğıcı (<c>points_ledger.period_start</c>).</param>
    /// <param name="monthStart">Cari təqvim ayının ilk günü — «bu ay +N xal» sətri üçün.</param>
    Task<PointsCardSummary> GetCardSummaryAsync(
        TenantScope tenantScope, Guid employeeId,
        DateOnly periodStart, DateOnly monthStart,
        CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IPointsEntryRepository.GetCardSummaryAsync` portunu implement etmir — " +
            "xal balansı oxuna bilmir. Sıfır QAYTARILMIR: mövcud xalı «0» göstərmək işçiyə " +
            "qazandığının itdiyini deyərdi.");

    /// <summary>
    /// K-17 — işçinin CARİ DÖVRDƏKİ öz xal sətirləri («Xal detalı» ekranı üçün).
    ///
    /// <para>
    /// <b>Niyə xülasədən ayrı:</b> <see cref="GetCardSummaryAsync"/> kartın üç rəqəmini
    /// SQL-də cəmləyir və şəbəkədən sətir keçirmir — bu, doğru qərardır. Lakin işçi «bu
    /// xallar HARADAN gəldi?» sualına cavab ala bilmirdi: detal ekranı üçün sətirlərin
    /// özü lazımdır. Python-da eyni ayrım var (<c>points_balance_summary</c> ↔ detal görünüşü).
    /// </para>
    ///
    /// <para>
    /// <b>Yalnız ÖZ sətirləri:</b> <paramref name="employeeId"/> filtri portun müqaviləsidir —
    /// çağıran başqa işçinin sətirlərini bu yolla oxuya bilməz.
    /// </para>
    ///
    /// <para>
    /// <b>Say məhdudlaşdırılır</b> (<paramref name="limit"/>): dövr ərzində minlərlə sətir
    /// ola bilər və kiosk ekranı onları göstərə bilməz. Ən yenilər əvvəl gəlir.
    /// </para>
    ///
    /// <para>
    /// Default impl QƏSDƏN atır — boş siyahı «xal qazanmamısan» kimi oxunardı.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<PointsEntry>> ListForEmployeeAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly periodStart, int limit,
        CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IPointsEntryRepository.ListForEmployeeAsync` portunu implement etmir — " +
            "xal detalı oxuna bilmir. Boş siyahı QAYTARILMIR: o, işçiyə xal qazanmadığını deyərdi.");
}
