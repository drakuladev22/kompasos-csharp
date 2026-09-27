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

/// <summary>
/// FAZA 6 — bayram təqviminin YAZI portu (idarəetmə ekranı).
///
/// <para>
/// <b>Niyə oxu portundan AYRIDIR:</b> <see cref="IHolidayCalendar"/>-ı hesablama qatı
/// (<c>AnnualLeaveEntitlementService</c>) istifadə edir və onun bayram YAZMAQ imkanı
/// OLMAMALIDIR. Tək geniş port hesablamaya təsadüfən yazma səlahiyyəti verərdi.
/// </para>
///
/// <para>
/// <b>Default impl-lər <see cref="NotSupportedException"/> atır</b> — sükutla «əlavə
/// edildi» qaytaran adapter HR-ə işi bitmiş göstərər, təqvim isə boş qalardı və
/// məzuniyyət sayımı səssizcə bayramsız davam edərdi.
/// </para>
/// </summary>
public interface IHolidayCalendarWriter
{
    /// <summary>Bir ilin bayramları — ad və «keçirilmiş» nişanı ilə.</summary>
    Task<IReadOnlyList<PublicHoliday>> ListYearAsync(
        TenantScope scope, int year, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IHolidayCalendarWriter.ListYearAsync` portunu implement etmir.");

    /// <summary>
    /// Bayram əlavə edir.
    /// </summary>
    /// <returns>
    /// <c>true</c> — əlavə edildi; <c>false</c> — həmin tarix ARTIQ var (PK toqquşması).
    /// Toqquşma istisna ATMIR: təkrar tarix operator səhvidir, sistem nasazlığı deyil.
    /// </returns>
    Task<bool> AddAsync(
        TenantScope scope, DateOnly date, string titleAz, bool isObserved, Guid createdBy,
        CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IHolidayCalendarWriter.AddAsync` portunu implement etmir — "
            + "bayram SAXLANILA bilmir. Sükutla uğur qaytarılmır.");

    /// <summary><c>true</c> — silindi; <c>false</c> — belə tarix yox idi.</summary>
    Task<bool> RemoveAsync(TenantScope scope, DateOnly date, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IHolidayCalendarWriter.RemoveAsync` portunu implement etmir.");
}

/// <summary>
/// Bir rəsmi bayram günü.
/// </summary>
/// <param name="IsObserved">
/// Həftəsonuna düşdüyü üçün KEÇİRİLMİŞ iş günü. Audit «niyə məhz bu gün bayramdır?»
/// sualına cavab tapmalıdır — yoxsa növbəti il kimsə onu «səhv sətir» sanıb silər.
/// </param>
public sealed record PublicHoliday(DateOnly Date, string TitleAz, bool IsObserved);

/// <summary>
/// Təqvimə bayram əlavə olundu — «Bildirişlər» bu hadisədən qidalanır (sahibin sualı,
/// 2026-09-27: «bayram bildirişləri notifications-a düşür?» — düşmürdü, hadisə yox idi).
/// </summary>
public sealed record HolidayAddedEvent(
    Guid TenantId, DateOnly Date, string TitleAz, Guid AddedBy, DateTimeOffset OccurredAt)
    : KompasOS.Core.Domain.IDomainEvent;
