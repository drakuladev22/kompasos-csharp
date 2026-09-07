using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// «İCAZƏSİZ QAYIB» aşkarlanması üçün oxu/yazı portu (SPEC <c>detect_absences</c>).
///
/// <para>
/// <b>Niyə <see cref="IAttendanceRepository"/> kifayət etmirdi:</b> onun
/// <c>ListExpectedOnAsync</c>-i YALNIZ <c>attendance_records</c>-u süzür. Heç gəlməyən
/// işçinin isə orada sətri ÜMUMİYYƏTLƏ YOXDUR — yeganə INSERT yolu kioskdakı check-in-dir.
/// Yəni ən ağır hal (10 gün işə çıxmayan işçi) mövcud portla görünmür. Gözlənilən heyət
/// <c>shift_assignments</c>-dən gəlməlidir.
/// </para>
/// <para>
/// <b>Niyə ayrıca port, ambient tenant deyil:</b> aşkarlama fon prosesidir və orada login
/// olmuş aktor yoxdur; <see cref="IAttendanceRepository"/> isə kirayəçini ambient
/// kontekstdən oxuyur (imzalarında tenant daşımır). Bu port <see cref="TenantScope"/>-u
/// AÇIQ alır.
/// </para>
/// </summary>
public interface IAbsenceDetectionStore
{
    /// <summary>
    /// Günü BİTMİŞ, planlı iş günü olan, lakin təsdiqlənmiş gəlişi olmayan işçilər.
    ///
    /// <para>
    /// <b>Gün sərhədi MAĞAZANIN qurşağındadır:</b> UTC gecə yarısı ilə işləsək, UTC+4
    /// mağazada gün hələ bitməmiş 4 saat qabaq «qayıb» yazılardı.
    /// </para>
    /// <para>
    /// <paramref name="lookbackDays"/> — neçə gün geriyə baxılsın. Sıfırdan böyük olması
    /// dayanma müddətindən sonra sistemin özünü TUTMASINA imkan verir; sərhədsiz sorğu isə
    /// hər turda bütün tarixi yenidən oxuyardı.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<AbsenceCandidate>> ListCandidatesAsync(
        TenantScope tenantScope, DateTimeOffset now, int lookbackDays, CancellationToken ct = default);

    /// <summary>
    /// Bayrağı yazır — sətir yoxdursa YARADIR.
    ///
    /// <para>
    /// <b>İdempotentdir:</b> yazı yalnız <c>check_in_status &lt;&gt; 'VERIFIED'</c> VƏ
    /// <c>is_unauthorized_absence = FALSE</c> olduqda baş verir. Təkrar tur nə sətri
    /// ikiləşdirir, nə bildirişi.
    /// </para>
    /// </summary>
    /// <returns><c>true</c> — bayraq BU çağırışda yazıldı.</returns>
    Task<bool> MarkAbsenceAsync(
        TenantScope tenantScope, AbsenceCandidate candidate, DateTimeOffset detectedAt,
        CancellationToken ct = default);
}

/// <summary>
/// Bir «qayıb namizədi» — planlı iş günü + (varsa) mövcud davamiyyət sətri.
/// </summary>
/// <param name="RecordId">
/// Mövcud <c>attendance_records</c> sətrinin id-si. <c>null</c> = işçi ÜMUMİYYƏTLƏ
/// gəlməyib (sətir yoxdur) — məhz bu hal əvvəlki portla görünmürdü.
/// </param>
/// <param name="Status">
/// Mövcud sətrin statusu; sətir yoxdursa <see cref="AttendanceStatus.NotStarted"/>.
/// </param>
public sealed record AbsenceCandidate(
    Guid EmployeeId,
    Guid StoreId,
    DateOnly WorkDate,
    Guid? RecordId,
    AttendanceStatus Status);
