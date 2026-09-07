using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 4 / <c>detect_absences</c> — gün sonunda «İCAZƏSİZ QAYIB» təyinetməsi.
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="AttendanceRecord.MarkUnauthorizedAbsence"/> tam yazılmışdı,
/// lakin produksiyada onu HEÇ KİM çağırmırdı. Halbuki OXUYANLAR var idi: aylıq hesabatın
/// «icazəsiz qayıb» sütunu (<c>count(*) FILTER (WHERE ar.is_unauthorized_absence)</c>) və
/// işçi-itkisi riski (<c>signals.UnauthorizedAbsences &gt; 0</c>). Nəticə: ay ərzində 10
/// planlı günə gəlməyən işçi HR-ə «0 icazəsiz qayıb» kimi görünürdü və davamiyyət
/// pozuntusu çəkisi (<c>ATTRITION_ATTENDANCE_VIOLATION_WEIGHT</c>) heç vaxt tətbiq olunmurdu.
/// </para>
///
/// <para>
/// <b>Qayda aqreqatda qalır:</b> use case yalnız namizədləri gəzir; «qayıbdırmı» qərarını
/// <see cref="AttendanceRecord.MarkUnauthorizedAbsence"/> verir (istirahət günü → yox,
/// təsdiqlənmiş gəliş → yox, artıq işarələnib → yox). Yazı isə şərti SQL-dədir, yəni
/// paralel iki tur eyni sətri iki dəfə işarələyə bilmir.
/// </para>
/// </summary>
public sealed class DetectAbsencesUseCase
{
    private readonly IAbsenceDetectionStore _store;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    /// <summary>
    /// Neçə gün geriyə baxılır. <b>Root parametri DEYİL:</b> bu, biznes qaydası deyil,
    /// dayanmadan sonra özünü tutma pəncərəsidir — sahibkarın onu dəyişməsi heç bir
    /// davranışı «düzgünləşdirmir», yalnız işin ağırlığını artırır.
    /// </summary>
    public const int LookbackDays = 7;

    public DetectAbsencesUseCase(
        IAbsenceDetectionStore store,
        IServerClock clock,
        IDomainEventDispatcher events,
        IAuditLog audit)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
    }

    /// <summary>Bir kirayəçi üzrə tur.</summary>
    /// <returns>BU turda işarələnən sətir sayı.</returns>
    public async Task<int> RunAsync(TenantScope scope, Guid tenantId, CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            // Fail-closed: doğrulanmamış saatla «günü bitib» qərarı işçiyə HAQSIZ qayıb
            // yazardı və bu, aylıq hesabata düşürdü.
            await _audit.WriteAsync("attendance.absence_scan.untrusted_clock", null, scope, ct)
                .ConfigureAwait(false);
            return 0;
        }

        var candidates = await _store
            .ListCandidatesAsync(scope, now, LookbackDays, ct).ConfigureAwait(false);

        var marked = 0;
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();

            var record = AttendanceRecord.Reconstitute(
                id: candidate.RecordId ?? Guid.NewGuid(),
                tenantId: tenantId,
                employeeId: candidate.EmployeeId,
                storeId: candidate.StoreId,
                workDate: candidate.WorkDate,
                status: candidate.Status,
                requestedAt: null, verifiedAt: null, verifiedBy: null, rejection: null,
                isLate: false, lateMinutes: 0, toleranceMinutes: 0,
                isUnauthorizedAbsence: false, ntpVerified: false, escalatedAt: null);

            // Sorğu istirahət günlərini onsuz da süzür; `false` ötürmək qaydanın hansı
            // sualı cavabladığını aqreqatda AÇIQ saxlayır.
            if (!record.MarkUnauthorizedAbsence(isOffDay: false, now)) continue;

            if (!await _store.MarkAbsenceAsync(scope, candidate, now, ct).ConfigureAwait(false))
            {
                // Başqa tur qabaqladı — hadisə YAYILMIR (əks halda bildiriş ikiləşərdi).
                record.DiscardEvents();
                continue;
            }

            await _events.DispatchAllAsync(record.CollectEvents(), ct).ConfigureAwait(false);
            await _audit.WriteAsync(
                $"attendance.absence_detected:{candidate.WorkDate:yyyy-MM-dd}",
                candidate.EmployeeId, scope, ct).ConfigureAwait(false);
            marked++;
        }

        return marked;
    }
}
