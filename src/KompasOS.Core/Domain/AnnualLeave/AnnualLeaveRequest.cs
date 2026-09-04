using System;

namespace KompasOS.Core.Domain.AnnualLeave;

/// <summary>SPEC Faza 4 — <c>annual_leave_requests.status</c> DB CHECK ilə eyni.</summary>
public enum AnnualLeaveStatus
{
    PendingApproval = 0,
    Approved = 1,
    Rejected = 2,
}

public static class AnnualLeaveStatusExtensions
{
    public static bool IsDecided(this AnnualLeaveStatus s) => s != AnnualLeaveStatus.PendingApproval;
}

/// <summary>
/// SPEC Faza 4 — İllik məzuniyyət sorğusu (Python <c>annual_leave.py</c> köçürməsi, 781 → kompakt).
/// <para>
/// Vəziyyət maşını (PENDING → APPROVED → cancel_approved/return_early → REJECTED / APPROVED-qısaldılmış):
/// </para>
/// <para>
/// <b>CANCELLED statusu YOXDUR (migrations/037):</b> təsdiqlənmiş məzuniyyətin ləğvi
/// APPROVED → REJECTED keçididir; sub-vəziyyət <see cref="DecisionNote"/>-un prefiksində saxlanılır.
/// </para>
/// <para>
/// <b>Xəstəlik icazəsi (HR-5):</b> mövcud approve-un sıfır-çıxımlı halıdır — <c>DeductedDays=0</c>,
/// <c>DecisionNote</c> «XƏSTƏLİK İCAZƏSİ: ...» ilə başlayır. Yeni status YARADILMIR.
/// </para>
/// </summary>
public sealed class AnnualLeaveRequest : AggregateRoot
{
    public const string CancellationPrefix = "LƏĞV:";
    public const string EarlyReturnPrefix = "ERKƏN QAYIDIŞ:";
    public const string SickLeavePrefix = "XƏSTƏLİK İCAZƏSİ:";
    public const int MinDecisionReasonLength = 10;
    public const int MinSickDocumentReferenceLength = 5;

    public AnnualLeaveRequest(
        Guid requestId, Guid tenantId, Guid employeeId,
        DateOnly startDate, DateOnly endDate, DateTimeOffset createdAt)
    {
        RequireUtc(createdAt, nameof(createdAt));
        // DB chk_annual_leave_request_range təkrarlanır.
        if (endDate < startDate)
            throw new InvalidOperationException(
                "Məzuniyyətin son tarixi başlanğıcdan əvvəl ola bilməz.");

        Id = requestId;
        TenantId = tenantId;
        EmployeeId = employeeId;
        StartDate = startDate;
        EndDate = endDate;
        CreatedAt = createdAt;
        Status = AnnualLeaveStatus.PendingApproval;

        RecordEvent(new AnnualLeaveRequestedEvent(
            requestId, tenantId, employeeId, startDate, endDate, createdAt));
    }

    /// <summary>
    /// DB sətrindən BƏRPA (hidrasiya) — <c>Fine.Reconstitute</c> ilə eyni naxış.
    /// <para>
    /// <b>Qərar metodlarından KEÇMİR:</b> <see cref="Approve"/>/<see cref="Reject"/> hər çağırışda
    /// <c>AnnualLeaveDecidedEvent</c> yazır və <see cref="EnsureDecidable"/> ilə «artıq qərar alıb»
    /// yoxlamasına ilişərdi. Ona görə sahələr birbaşa doldurulur, konstruktorun yazdığı
    /// <c>AnnualLeaveRequestedEvent</c> isə <see cref="AggregateRoot.DiscardEvents"/> ilə atılır —
    /// bərpa «yeni sorğu yaradıldı» demək deyil.
    /// </para>
    /// </summary>
    public static AnnualLeaveRequest Reconstitute(
        Guid requestId, Guid tenantId, Guid employeeId,
        DateOnly startDate, DateOnly endDate, DateTimeOffset createdAt,
        AnnualLeaveStatus status,
        decimal? deductedDays,
        Guid? approvedBy,
        DateTimeOffset? decidedAt,
        string? decisionNote)
    {
        var req = new AnnualLeaveRequest(requestId, tenantId, employeeId, startDate, endDate, createdAt);
        req.DiscardEvents();
        req.Status = status;
        req.DeductedDays = deductedDays;
        req.ApprovedBy = approvedBy;
        req.DecidedAt = decidedAt;
        req.DecisionNote = decisionNote;
        return req;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid EmployeeId { get; }
    public DateOnly StartDate { get; private set; }
    public DateOnly EndDate { get; private set; }
    public DateTimeOffset CreatedAt { get; }

    public AnnualLeaveStatus Status { get; private set; }
    public decimal? DeductedDays { get; private set; }
    public Guid? ApprovedBy { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    public string? DecisionNote { get; private set; }

    /// <summary>Təqvim günü sayı (hər iki uc DAXİL). Balansdan çıxılan gün DEYİL —
    /// <see cref="DeductedDays"/> Shift Matrix-ə görə çağıran tərəfindən hesablanır.</summary>
    public int CalendarDays => (EndDate.DayNumber - StartDate.DayNumber) + 1;

    public bool IsCancelled => DecisionNote?.StartsWith(CancellationPrefix, StringComparison.Ordinal) == true;
    public bool IsEarlyReturn => DecisionNote?.StartsWith(EarlyReturnPrefix, StringComparison.Ordinal) == true;
    public bool IsSickLeave => DecisionNote?.StartsWith(SickLeavePrefix, StringComparison.Ordinal) == true;

    public bool Covers(DateOnly day) => day >= StartDate && day <= EndDate;

    // ─────────────────────────── QƏRAR ─────────────────────────── //

    /// <summary>Təsdiq — çıxılan gün TƏSDİQ ANINDA dondurulur (matris sonradan dəyişsə köhnə sorğu dəyişməz).</summary>
    public void Approve(Guid approverId, DateTimeOffset decidedAt, decimal deductedDays)
    {
        if (deductedDays < 0m)
            throw new InvalidOperationException("Çıxılan gün mənfi ola bilməz — balans artardı.");
        Decide(approved: true, approverId, decidedAt, note: null);
        DeductedDays = decimal.Round(deductedDays, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>Xəstəlik icazəsi (HR-5) — approve-un sıfır-çıxımlı halı, sənəd istinadı MƏCBURİDİR.</summary>
    public void ApproveAsSickLeave(Guid approverId, DateTimeOffset decidedAt, string documentReference)
    {
        var cleaned = (documentReference ?? string.Empty).Trim();
        if (cleaned.Length < MinSickDocumentReferenceLength)
            throw new InvalidOperationException(
                $"Xəstəlik vərəqəsinin istinadı minimum {MinSickDocumentReferenceLength} simvol olmalıdır.");
        Decide(approved: true, approverId, decidedAt, note: $"{SickLeavePrefix} {cleaned}");
        DeductedDays = 0m;
    }

    /// <summary>Rədd — səbəb MƏCBURİDİR.</summary>
    public void Reject(Guid approverId, DateTimeOffset decidedAt, string reason)
    {
        Decide(approved: false, approverId, decidedAt, note: RequireReason(reason));
    }

    /// <summary>Qərar verilə bilərmi — HEÇ NƏ DƏYİŞDİRMİR (təsdiq axını balans azaltmasından ƏVVƏL çağıra bilər).</summary>
    public void EnsureDecidable(Guid approverId)
    {
        RequirePending("Bu sorğu artıq qərar alıb.");
        if (approverId == EmployeeId)
            // Vəzifə ayrılığı: HR işçisinin ÖZÜNDƏ can_manage_leave_balances var, ona görə struktur qadağa.
            throw new InvalidOperationException(
                "İşçi öz məzuniyyət sorğusunu özü təsdiqləyə/rədd edə bilməz.");
    }

    private void Decide(bool approved, Guid approverId, DateTimeOffset decidedAt, string? note)
    {
        RequireUtc(decidedAt, nameof(decidedAt));
        EnsureDecidable(approverId);
        Status = approved ? AnnualLeaveStatus.Approved : AnnualLeaveStatus.Rejected;
        ApprovedBy = approverId;
        DecidedAt = decidedAt;
        DecisionNote = note;

        RecordEvent(new AnnualLeaveDecidedEvent(
            Id, TenantId, EmployeeId, approverId, approved, note, DeductedDays, decidedAt));
    }

    // ─────────────────────────── LƏĞV və ERKƏN QAYIDIŞ ─────────────────────────── //

    /// <summary>Təsdiqlənmiş məzuniyyəti ləğv edir, dondurulmuş <see cref="DeductedDays"/>-i qaytarır.
    /// Başlamış məzuniyyət ləğv edilmir (qismən qaytarma <see cref="ReturnEarly"/>-də).</summary>
    public decimal CancelApproved(Guid cancelledBy, DateTimeOffset cancelledAt, string reason, DateOnly today)
    {
        if (Status != AnnualLeaveStatus.Approved)
            throw new InvalidOperationException("Yalnız TƏSDİQLƏNMİŞ məzuniyyət ləğv edilə bilər.");
        if (StartDate <= today)
            throw new InvalidOperationException("Başlamış məzuniyyət ləğv edilə bilməz.");

        var restored = DeductedDays ?? 0m;
        RequireUtc(cancelledAt, nameof(cancelledAt));
        Status = AnnualLeaveStatus.Rejected;
        ApprovedBy = cancelledBy;
        DecidedAt = cancelledAt;
        DecisionNote = $"{CancellationPrefix} {RequireReason(reason)}";

        RecordEvent(new AnnualLeaveCancelledEvent(
            Id, TenantId, EmployeeId, cancelledBy, restored, cancelledAt));
        return restored;
    }

    /// <summary>Erkən qayıdış — məzuniyyət başlayıb, işçi işə qayıdır. Qalan gün balansa qayıdır.
    /// STATUS APPROVED QALIR, EndDate qısaldılır, DeductedDays consumed-a düşür.</summary>
    public decimal ReturnEarly(
        Guid cancelledBy, DateTimeOffset cancelledAt, string reason,
        DateOnly returnDate, decimal consumedDays)
    {
        if (Status != AnnualLeaveStatus.Approved)
            throw new InvalidOperationException(
                "Yalnız TƏSDİQLƏNMİŞ məzuniyyətdən erkən qayıdış mümkündür.");
        if (returnDate < StartDate)
            throw new InvalidOperationException(
                "Məzuniyyət hələ başlamayıb — tam ləğv `CancelApproved` ilə edilir.");
        if (returnDate > EndDate)
            throw new InvalidOperationException("Məzuniyyət artıq bitib — qaytarılacaq gün qalmayıb.");

        var frozen = DeductedDays ?? 0m;
        var consumed = decimal.Round(consumedDays, 2, MidpointRounding.AwayFromZero);
        if (consumed < 0m)
            throw new InvalidOperationException("Xərclənmiş gün mənfi ola bilməz.");
        if (consumed > frozen)
            // Sükutla sıxmaq balansı gizlicə yeyərdi (CLAUDE.md §6).
            throw new InvalidOperationException(
                "Xərclənmiş gün təsdiq anında dondurulmuş gündən çox ola bilməz.");

        var restored = decimal.Round(frozen - consumed, 2, MidpointRounding.AwayFromZero);
        RequireUtc(cancelledAt, nameof(cancelledAt));
        // EndDate = returnDate - 1 gün; StartDate-dən aşağı düşmür.
        var previousDayNumber = returnDate.DayNumber - 1;
        var newEndDayNumber = Math.Max(StartDate.DayNumber, previousDayNumber);
        EndDate = DateOnly.FromDayNumber(newEndDayNumber);
        DeductedDays = consumed;
        // Status APPROVED QALIR — xərclənmiş günlər həqiqətən istifadə olunub.
        ApprovedBy = cancelledBy;
        DecidedAt = cancelledAt;
        DecisionNote = $"{EarlyReturnPrefix} {RequireReason(reason)}";

        RecordEvent(new AnnualLeaveEarlyReturnEvent(
            Id, TenantId, EmployeeId, cancelledBy, returnDate, consumed, restored, cancelledAt));
        return restored;
    }

    private void RequirePending(string message)
    {
        if (Status.IsDecided())
            throw new InvalidOperationException(message);
    }

    private static string RequireReason(string reason)
    {
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinDecisionReasonLength)
            throw new InvalidOperationException(
                $"Qərar səbəbi minimum {MinDecisionReasonLength} simvol olmalıdır.");
        return cleaned;
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

public sealed record AnnualLeaveRequestedEvent(
    Guid RequestId, Guid TenantId, Guid EmployeeId,
    DateOnly StartDate, DateOnly EndDate, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record AnnualLeaveDecidedEvent(
    Guid RequestId, Guid TenantId, Guid EmployeeId, Guid ApproverId,
    bool Approved, string? Reason, decimal? DeductedDays,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record AnnualLeaveCancelledEvent(
    Guid RequestId, Guid TenantId, Guid EmployeeId, Guid CancelledBy,
    decimal RestoredDays, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record AnnualLeaveEarlyReturnEvent(
    Guid RequestId, Guid TenantId, Guid EmployeeId, Guid ReturnedBy,
    DateOnly ReturnDate, decimal ConsumedDays, decimal RestoredDays,
    DateTimeOffset OccurredAt) : IDomainEvent;
