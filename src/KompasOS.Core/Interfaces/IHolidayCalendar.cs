using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// FAZA 6 — RƏSMİ BAYRAM təqvimi.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>AnnualLeavePolicy.CountLeaveDays</c> <c>WORKING_DAYS</c> rejimində
/// yalnız şənbə/bazarı çıxarırdı, rəsmi bayramları YOX — çünki təqvim portu ümumiyyətlə yox
/// idi. Nəticə işçinin ƏLEYHİNƏ idi: 1–10 yanvar arası məzuniyyət götürən işçinin
/// balansından bayram günləri də silinirdi.
/// </para>
///
/// <para>
/// <b>Niyə koda bərk-yazılmır:</b> Azərbaycanda bayram günləri hər il fərman ilə təyin
/// olunur (Novruz və Qurban bayramının tarixi dəyişir, həftəsonuna düşən bayram iş gününə
/// KEÇİRİLİR). Koda yazılmış siyahı hər yanvar köhnəlirdi və düzəlişi bizdən asılı olardı.
/// </para>
///
/// <para>
/// <b>Default impl BOŞ dəst qaytarır və bu QƏSDƏNdir</b> — digər portlardan fərqli olaraq
/// burada istisna ATILMIR: bayram siyahısı olmadan hesablama YENƏ DÜZGÜNDÜR, sadəcə
/// işçiyə bir az az əlverişlidir (mövcud davranışın eynisi). İstisna atsaydıq, təqvim
/// doldurulmayan hər kirayəçidə məzuniyyət təsdiqi TAM DAYANARDI — qorumanın özü zərər
/// verərdi.
/// </para>
/// </summary>
public interface IHolidayCalendar
{
    /// <summary>
    /// Verilmiş aralıqdakı rəsmi bayram günləri.
    /// </summary>
    /// <returns>
    /// Bayram tarixləri. Boş dəst = «bu aralıqda bayram yoxdur» VƏ YA «təqvim
    /// doldurulmayıb» — ikisi bu port səviyyəsində fərqləndirilmir
    /// (<see cref="IsConfiguredAsync"/> bax).
    /// </returns>
    Task<IReadOnlySet<DateOnly>> HolidaysBetweenAsync(
        TenantScope scope, DateOnly from, DateOnly to, CancellationToken ct = default)
        => Task.FromResult<IReadOnlySet<DateOnly>>(new HashSet<DateOnly>());

    /// <summary>
    /// Təqvimin bu il üçün DOLDURULUB-doldurulmadığı — ekranlar «bayramlar nəzərə
    /// alınmadı» xəbərdarlığını buna görə göstərir.
    /// <para>
    /// Boş nəticəni «bayram yoxdur»dan ayırd etmək üçün lazımdır: HR düzgün hesablanmış
    /// rəqəmlə uydurulmuş rəqəmi fərqləndirə bilməlidir.
    /// </para>
    /// </summary>
    Task<bool> IsConfiguredAsync(TenantScope scope, int year, CancellationToken ct = default)
        => Task.FromResult(false);
}
