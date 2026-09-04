// ---------------------------------------------------------------------------
// SPEC bölmə 4 — MORNING CHECK-IN HANDSHAKE aqreqatı.
// ---------------------------------------------------------------------------
// Bu, 3-STEP LEAVE VERIFICATION-dan FƏRQLİ, ONDAN ƏVVƏL baş verən axındır:
// icazə/qayıdış GÜN ƏRZİNDƏ, bu isə GÜNÜN ƏVVƏLİNDƏ.
//
// VƏZİYYƏT MAŞINI:
//   ⚪ NotStarted
//         ↓ [STEP A: İşə Başladım]  (Kiosk, NTP-yə qarşı yoxlanılmış möhür)
//   🟡 PendingVerification
//         ↓                ↓                    ↓
//   [STEP C: Təsdiq]   [STEP C: Rədd]      [45 dəq. timeout]
//         ↓                ↓                    ↓
//   🟢 Verified        ⚪ NotStarted        HR_Admin/CEO manual həlli
//                     (+ HR-a bildiriş)
//
// "İcazəsiz Qayıb" qaydası: gün off-day kimi işarələnməyibsə VƏ həmin gün üçün
// 🟢 Verified qeyd YOXDURSA → avtomatik "İcazəsiz Qayıb".
// ---------------------------------------------------------------------------
#nullable enable
using System;
using System.Collections.Generic;
using KompasOS.Core.Domain;

namespace KompasOS.Core.Domain.Attendance;

/// <summary>
/// STEP C rədd yolu — HR_Admin/Store Manager-ə araşdırma üçün gedir.
/// Python-daki <c>RejectionDetails</c> value object-inin qarşılığı.
/// </summary>
public sealed record RejectionDetails(Guid OperatorId, string Reason, DateTimeOffset RejectedAt);

/// <summary>
/// Morning Check-in gecikmə qiymətləndirməsi (SPEC bölmə 4).
/// <para>QAYDA: gecikmə TABEL üçün işarələnir — AYRICA CƏRİMƏ YARATMIR.</para>
/// </summary>
public readonly record struct LatenessAssessment(
    bool IsLate,
    int LateMinutes,
    int ToleranceMinutes,
    DateTimeOffset? ScheduledStart)
{
    /// <summary>HƏMİŞƏ <c>false</c> — gecikmə özü cərimə yaratmır (bölmə 4).</summary>
    public bool CreatesFine => false;

    /// <summary>Növbəsi/scheduled_start olmayan işçi üçün boş qiymətləndirmə.</summary>
    public static LatenessAssessment None(int toleranceMinutes) =>
        new(false, 0, toleranceMinutes, null);
}

/// <summary>
/// SPEC bölmə 4 — Morning Check-in axını üçün aqreqat kök.
/// <para>
/// Bir işçinin bir günə aid davamiyyət qeydi. Mütasiya metodları vəziyyət maşınını
/// zorla saxlayır və hadisələri <see cref="AggregateRoot.RecordEvent"/> ilə TOPLAYIR —
/// yayım use case-in save-dən SONRA <see cref="AggregateRoot.CollectEvents"/> çağırışı
/// ilə <see cref="Interfaces.IDomainEventDispatcher"/>-ə həvalə olur (CLAUDE.md §3).
/// </para>
/// </summary>
public sealed class AttendanceRecord : AggregateRoot
{
    /// <summary>Rədd səbəbi üçün minimum uzunluq — override səbəbi ilə eyni standart.</summary>
    public const int MinRejectReasonLength = 10;

    public AttendanceRecord(
        Guid id,
        Guid tenantId,
        Guid employeeId,
        Guid storeId,
        DateOnly workDate,
        AttendanceStatus status = AttendanceStatus.NotStarted)
    {
        Id = id;
        TenantId = tenantId;
        EmployeeId = employeeId;
        StoreId = storeId;
        WorkDate = workDate;
        Status = status;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid EmployeeId { get; }
    public Guid StoreId { get; }
    public DateOnly WorkDate { get; }

    public AttendanceStatus Status { get; private set; }
    public DateTimeOffset? RequestedAt { get; private set; }
    public DateTimeOffset? VerifiedAt { get; private set; }
    public Guid? VerifiedBy { get; private set; }
    public RejectionDetails? Rejection { get; private set; }
    public DateTimeOffset? EscalatedAt { get; private set; }
    public bool NtpVerified { get; private set; }
    public LatenessAssessment? Lateness { get; private set; }
    public bool IsUnauthorizedAbsence { get; private set; }

    /// <summary>Neçə dəfə rədd edilib — təkrarlanan rədd araşdırma siqnalıdır.</summary>
    public int RejectionCount { get; private set; }

    // ------------------------------ STEP A ---------------------------------- //

    /// <summary>STEP A — Kiosk-da [İşə Başladım]. Status 🟡 olur.</summary>
    public void RequestCheckIn(DateTimeOffset requestedAt, bool ntpVerified)
    {
        RequireUtc(requestedAt, nameof(requestedAt));

        if (Status == AttendanceStatus.Verified)
            throw new InvalidOperationException("Siz artıq bu gün işə başlamısınız.");
        if (Status == AttendanceStatus.PendingVerification)
            throw new InvalidOperationException("Kamera Operatorunun təsdiqini gözləyin.");

        RequestedAt = requestedAt;
        NtpVerified = ntpVerified;
        Status = AttendanceStatus.PendingVerification;
        IsUnauthorizedAbsence = false;
        EscalatedAt = null;

        RecordEvent(new MorningCheckInRequestedEvent(
            Id, TenantId, EmployeeId, StoreId, requestedAt, ntpVerified, requestedAt));
    }

    // ------------------------------ STEP C ---------------------------------- //

    /// <summary>
    /// STEP C — [İşçini Təsdiqlə]. Bölmə 4: «günün rəsmi başlama vaxtı bu an
    /// kimi qeydə alınır». Gecikmə hesablanır, lakin cərimə yaratmır.
    /// </summary>
    public LatenessAssessment Verify(
        Guid operatorId,
        DateTimeOffset verifiedAt,
        DateTimeOffset? scheduledStart,
        int lateToleranceMinutes)
    {
        RequireUtc(verifiedAt, nameof(verifiedAt));
        RequireVerifiable();

        var lateness = AssessLateness(verifiedAt, scheduledStart, lateToleranceMinutes);

        VerifiedAt = verifiedAt;
        VerifiedBy = operatorId;
        Status = AttendanceStatus.Verified;
        Lateness = lateness;
        IsUnauthorizedAbsence = false;

        RecordEvent(new MorningCheckInVerifiedEvent(
            Id, TenantId, EmployeeId, StoreId, verifiedAt, operatorId,
            lateness.IsLate, scheduledStart, verifiedAt));
        return lateness;
    }

    /// <summary>
    /// STEP C rədd yolu (bölmə 4, ROBUSTLUQ düzəlişi). Status ⚪-ya qayıdır,
    /// HR_Admin/Store Manager-ə DƏRHAL bildiriş getməlidir (use case tərəfi).
    /// </summary>
    public void Reject(Guid operatorId, string reason, DateTimeOffset rejectedAt)
    {
        RequireUtc(rejectedAt, nameof(rejectedAt));
        RequireVerifiable();

        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinRejectReasonLength)
            throw new InvalidOperationException(
                $"Rədd səbəbi minimum {MinRejectReasonLength} simvol olmalıdır.");

        Rejection = new RejectionDetails(operatorId, cleaned, rejectedAt);
        RejectionCount++;
        // Bölmə 4: «status ⚪ Günə Başlamayıb-a QAYIDIR» — işçi yenidən cəhd edə bilər.
        Status = AttendanceStatus.NotStarted;
        RequestedAt = null;
        EscalatedAt = null;

        RecordEvent(new MorningCheckInRejectedEvent(
            Id, TenantId, EmployeeId, StoreId, operatorId, cleaned, rejectedAt));
    }

    // ----------------------------- TIMEOUT ---------------------------------- //

    /// <summary>
    /// 45 dəqiqəlik timeout — STEP 2 ilə EYNİ mexanizm (bölmə 4). Status 🟡 QALIR:
    /// işçi limbo-da qalmasın deyə HR_Admin/CEO manual təsdiq/rədd edə bilir,
    /// lakin sətir növbə ekranından itmir.
    /// </summary>
    public bool EscalateTimeout(DateTimeOffset now, int timeoutMinutes)
    {
        RequireUtc(now, nameof(now));
        if (Status != AttendanceStatus.PendingVerification) return false;
        if (EscalatedAt is not null || RequestedAt is null) return false;

        var waiting = (int)((now - RequestedAt.Value).TotalMinutes);
        if (waiting < timeoutMinutes) return false;

        EscalatedAt = now;
        RecordEvent(new VerificationTimeoutEscalatedEvent(
            Id, TenantId, EmployeeId, StoreId, waiting, now));
        return true;
    }

    // ------------------------- İCAZƏSİZ QAYIB -------------------------------- //

    /// <summary>Gün sonunda «İcazəsiz Qayıb» təyinetməsi (bölmə 4).</summary>
    /// <returns>Bayrağ BU çağırışda təyin edildisə <c>true</c>.</returns>
    public bool MarkUnauthorizedAbsence(bool isOffDay, DateTimeOffset now)
    {
        if (isOffDay) return false;
        if (Status == AttendanceStatus.Verified) return false;
        if (IsUnauthorizedAbsence) return false;

        IsUnauthorizedAbsence = true;
        RecordEvent(new UnauthorizedAbsenceDetectedEvent(
            Id, TenantId, EmployeeId, StoreId, WorkDate, now));
        return true;
    }

    // ------------------------------ BƏRPA ----------------------------------- //

    /// <summary>
    /// FAZA 6 / Y-27 — DB sətrindən aqreqatın BƏRPASI (Python <c>_row_to_entity</c> qarşılığı).
    ///
    /// <para>
    /// <b>Niyə ayrıca fabrik, konstruktor deyil:</b> adi konstruktor YENİ qeyd yaradır və
    /// vəziyyət keçidlərinin invariantlarını (məs. «təsdiq üçün status
    /// PENDING_VERIFICATION olmalıdır») zorlayır. Bərpa isə ARTIQ baş vermiş keçidlərin
    /// nəticəsini oxuyur — həmin yoxlamaları təkrar tətbiq etsək, bazadakı düzgün sətir
    /// yüklənə bilməzdi. Eyni naxış <see cref="KompasOS.Core.Domain.Fines.Fine.Reconstitute"/>-dədir.
    /// </para>
    ///
    /// <para>
    /// <b>Hadisə YAYILMIR:</b> bərpa domen hadisəsi deyil. Yükləmə zamanı hadisə toplansaydı,
    /// hər oxu Telegram bildirişi/cərimə axını tətikləyərdi.
    /// </para>
    /// </summary>
    public static AttendanceRecord Reconstitute(
        Guid id,
        Guid tenantId,
        Guid employeeId,
        Guid storeId,
        DateOnly workDate,
        AttendanceStatus status,
        DateTimeOffset? requestedAt,
        DateTimeOffset? verifiedAt,
        Guid? verifiedBy,
        RejectionDetails? rejection,
        bool isLate,
        int lateMinutes,
        int toleranceMinutes,
        bool isUnauthorizedAbsence,
        bool ntpVerified,
        DateTimeOffset? escalatedAt,
        int rejectionCount = 0)
    {
        var record = new AttendanceRecord(id, tenantId, employeeId, storeId, workDate, status)
        {
            RequestedAt = requestedAt,
            VerifiedAt = verifiedAt,
            VerifiedBy = verifiedBy,
            Rejection = rejection,
            IsUnauthorizedAbsence = isUnauthorizedAbsence,
            NtpVerified = ntpVerified,
            EscalatedAt = escalatedAt,
            RejectionCount = rejectionCount,
        };

        // Gecikmə YALNIZ qiymətləndirilmişsə bərpa olunur. `is_late=false, late_minutes=0`
        // həm «gecikmə yoxdur», həm «hələ qiymətləndirilməyib» ola bilər — ikisini ayırd
        // etmək üçün əlavə sütun lazımdır; onsuz `None` (gecikmə yoxdur) daha təhlükəsiz
        // oxunuşdur, çünki uydurma gecikmə tabelə yanlış qeyd salardı.
        record.Lateness = isLate || lateMinutes > 0
            ? new LatenessAssessment(isLate, lateMinutes, toleranceMinutes, ScheduledStart: null)
            : null;

        return record;
    }

    // ------------------------------ köməkçi --------------------------------- //

    /// <summary>STEP 1 ([İcazə İstəyirəm]) aktivdirmi — yalnız 🟢-dan (bölmə 4).</summary>
    public bool CanRequestLeave => Status == AttendanceStatus.Verified;

    public bool IsAwaitingOperator => Status == AttendanceStatus.PendingVerification;

    private void RequireVerifiable()
    {
        if (Status != AttendanceStatus.PendingVerification)
            throw new InvalidOperationException(
                $"Təsdiq/rədd üçün status '{AttendanceStatus.PendingVerification}' " +
                $"olmalıdır, cari: '{Status}'.");
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        // Bütün DateTimeOffset UTC olmalıdır (CLAUDE.md §4 — Vaxt).
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə (00:00) verilməlidir; verilib: {moment.Offset}.",
                field);
    }

    private static LatenessAssessment AssessLateness(
        DateTimeOffset verifiedAt,
        DateTimeOffset? scheduledStart,
        int toleranceMinutes)
    {
        if (scheduledStart is null)
            return LatenessAssessment.None(toleranceMinutes);
        RequireUtc(scheduledStart.Value, nameof(scheduledStart));
        if (toleranceMinutes < 0)
            throw new ArgumentOutOfRangeException(
                nameof(toleranceMinutes), "Gecikmə tolerantlığı mənfi ola bilməz.");

        var delta = verifiedAt - scheduledStart.Value;
        var raw = (int)delta.TotalMinutes;
        var late = Math.Max(0, raw - toleranceMinutes);
        return new LatenessAssessment(
            IsLate: late > 0,
            LateMinutes: late,
            ToleranceMinutes: toleranceMinutes,
            ScheduledStart: scheduledStart);
    }
}

// --------------------------- Domen hadisələri ------------------------------ //
// Hadisələr use case save-dən SONRA dispatcher-ə verilir (CLAUDE.md §3).
// AttendanceRecord aqreqatı ilə birlikdə yaşayan, İMMUTABLE record-lar.

public sealed record MorningCheckInRequestedEvent(
    Guid AttendanceRecordId,
    Guid TenantId,
    Guid EmployeeId,
    Guid StoreId,
    DateTimeOffset RequestedAt,
    bool NtpVerified,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record MorningCheckInVerifiedEvent(
    Guid AttendanceRecordId,
    Guid TenantId,
    Guid EmployeeId,
    Guid StoreId,
    DateTimeOffset VerifiedAt,
    Guid OperatorId,
    bool IsLate,
    DateTimeOffset? ScheduledStart,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record MorningCheckInRejectedEvent(
    Guid AttendanceRecordId,
    Guid TenantId,
    Guid EmployeeId,
    Guid StoreId,
    Guid OperatorId,
    string Reason,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record VerificationTimeoutEscalatedEvent(
    Guid AttendanceRecordId,
    Guid TenantId,
    Guid EmployeeId,
    Guid StoreId,
    int WaitingMinutes,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record UnauthorizedAbsenceDetectedEvent(
    Guid AttendanceRecordId,
    Guid TenantId,
    Guid EmployeeId,
    Guid StoreId,
    DateOnly WorkDate,
    DateTimeOffset OccurredAt) : IDomainEvent;
