using System;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.Exceptions;

/// <summary>SPEC — <c>exceptions.severity</c> DB CHECK ilə eyni.</summary>
public enum ExceptionSeverity
{
    Low = 0,
    Medium = 1,
    High = 2,
    Critical = 3,
}

/// <summary>SPEC — <c>exceptions.status</c>. DELETED yoxdur və olmayacaq (migrations/018 REVOKE DELETE):
/// rədd edilmiş istisna da «buna baxıldı» faktının sübutudur.</summary>
public enum ExceptionStatus
{
    Open = 0,
    Reviewed = 1,
    Dismissed = 2,
}

public static class ExceptionStatusExtensions
{
    public static bool IsOpen(this ExceptionStatus s) => s == ExceptionStatus.Open;
}

/// <summary>
/// SPEC Faza 3 — Vahid İstisna Jurnalının bir sətri (Python <c>exception_record.py</c> köçürməsi).
/// <para>
/// <b>İstisna CƏRİMƏ DEYİL və heç vaxt avtomatik cəriməyə çevrilmir</b> — «buna insan baxsın»
/// siqnalıdır. Vəziyyət maşını:
/// <c>Open → Reviewed (baxıldı, tədbir görüldü) / Open → Dismissed (baxıldı, əsassız sayıldı)</c>.
/// Hər iki keçid TERMİNALDIR (dedupe_key səbəbi ilə: «bir dəfə rədd etdim» sabah təkzib edilməsin).
/// </para>
/// <para>
/// <b><see cref="Dismiss"/> qeyd TƏLƏB EDİR, <see cref="MarkReviewed"/> etmir:</b> Reviewed arxasında
/// adətən başqa izlənə bilən əməliyyat var; Dismissed isə siqnalı SÖNDÜRÜR — səbəbsiz söndürmə
/// audit baxımından «izsiz silmə» ilə eynidir.
/// </para>
/// </summary>
public sealed class ExceptionRecord : AggregateRoot
{
    /// <summary>DB CHECK güzgüsü — sxem sərhədi.</summary>
    public const int MinSourceCodeLength = 3;
    /// <summary>DB CHECK: <c>char_length(trim(detail)) &gt;= 5</c>.</summary>
    public const int MinExceptionDetailLength = 5;
    /// <summary>Fallback — həqiqi mənbə <c>system_limits.EXCEPTION_REVIEW_NOTE_MIN_LENGTH</c>.</summary>
    public const int DefaultMinReviewNoteLength = 10;

    public ExceptionRecord(
        Guid exceptionId, Guid tenantId, string source,
        Guid employeeId, Guid storeId, string detail,
        DateTimeOffset createdAt,
        IReadOnlyDictionary<string, object>? context = null,
        ExceptionSeverity severity = ExceptionSeverity.Medium,
        ExceptionStatus status = ExceptionStatus.Open,
        string? dedupeKey = null,
        Guid? reviewedBy = null, DateTimeOffset? reviewedAt = null,
        string? reviewNote = null)
    {
        RequireUtc(createdAt, nameof(createdAt));
        var cleanedSource = (source ?? string.Empty).Trim().ToUpperInvariant();
        if (cleanedSource.Length < MinSourceCodeLength)
            throw new InvalidOperationException(
                $"Mənbə kodu minimum {MinSourceCodeLength} simvol olmalıdır.");
        var cleanedDetail = (detail ?? string.Empty).Trim();
        if (cleanedDetail.Length < MinExceptionDetailLength)
            throw new InvalidOperationException(
                $"İstisna izahı minimum {MinExceptionDetailLength} simvol olmalıdır.");
        // chk_exception_review güzgüsü.
        if (!status.IsOpen() && (reviewedBy is null || reviewedAt is null))
            throw new InvalidOperationException(
                "Bağlanmış istisna qərar verəni və qərar anını tələb edir.");
        if (reviewedAt is DateTimeOffset rat) RequireUtc(rat, nameof(reviewedAt));

        Id = exceptionId;
        TenantId = tenantId;
        Source = cleanedSource;
        EmployeeId = employeeId;
        StoreId = storeId;
        Detail = cleanedDetail;
        Context = context ?? new Dictionary<string, object>();
        Severity = severity;
        Status = status;
        DedupeKey = dedupeKey;
        ReviewedBy = reviewedBy;
        ReviewedAt = reviewedAt;
        ReviewNote = reviewNote;
        CreatedAt = createdAt;

        if (status.IsOpen())
            RecordEvent(new ExceptionRaisedEvent(
                exceptionId, tenantId, cleanedSource, employeeId, storeId, severity, dedupeKey, createdAt));
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public string Source { get; }
    public Guid EmployeeId { get; }
    public Guid StoreId { get; }
    public string Detail { get; }
    public IReadOnlyDictionary<string, object> Context { get; }
    public ExceptionSeverity Severity { get; }
    public ExceptionStatus Status { get; private set; }
    public string? DedupeKey { get; }
    public Guid? ReviewedBy { get; private set; }
    public DateTimeOffset? ReviewedAt { get; private set; }
    public string? ReviewNote { get; private set; }
    public DateTimeOffset CreatedAt { get; }

    public bool IsOpen => Status.IsOpen();
    public double AgeHours(DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        return (now - CreatedAt).TotalHours;
    }

    // ─────────────────────────── QƏRAR ─────────────────────────── //

    /// <summary>«Nəzərdən Keçirildi» — siqnala baxıldı və lazımi tədbir görüldü. Qeyd könüllüdür.</summary>
    public void MarkReviewed(Guid reviewedBy, DateTimeOffset reviewedAt,
        string? note = null, int minNoteLength = DefaultMinReviewNoteLength) =>
        Close(ExceptionStatus.Reviewed, reviewedBy, reviewedAt, note, minNoteLength, noteRequired: false);

    /// <summary>«Rədd Et» — tapıntı əsassız sayıldı. Qeyd MƏCBURİDİR.</summary>
    public void Dismiss(Guid reviewedBy, DateTimeOffset reviewedAt,
        string note, int minNoteLength = DefaultMinReviewNoteLength) =>
        Close(ExceptionStatus.Dismissed, reviewedBy, reviewedAt, note, minNoteLength, noteRequired: true);

    private void Close(ExceptionStatus newStatus, Guid reviewedBy, DateTimeOffset reviewedAt,
        string? note, int minNoteLength, bool noteRequired)
    {
        RequireUtc(reviewedAt, nameof(reviewedAt));
        if (!Status.IsOpen())
            throw new InvalidOperationException(
                $"İstisna artıq bağlanıb: '{Status}'.");

        var cleaned = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        var threshold = Math.Max(0, minNoteLength);
        if (noteRequired && (cleaned is null || cleaned.Length < threshold))
            throw new InvalidOperationException(
                $"Rədd qərarı minimum {threshold} simvolluq izah tələb edir.");
        if (cleaned is not null && cleaned.Length < threshold)
            throw new InvalidOperationException(
                $"Qərar qeydi minimum {threshold} simvol olmalıdır.");

        Status = newStatus;
        ReviewedBy = reviewedBy;
        ReviewedAt = reviewedAt;
        ReviewNote = cleaned;

        RecordEvent(new ExceptionReviewDecidedEvent(
            Id, TenantId, Source, EmployeeId, newStatus, reviewedBy, cleaned, reviewedAt));
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

public sealed record ExceptionRaisedEvent(
    Guid ExceptionId, Guid TenantId, string Source, Guid EmployeeId, Guid StoreId,
    ExceptionSeverity Severity, string? DedupeKey, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record ExceptionReviewDecidedEvent(
    Guid ExceptionId, Guid TenantId, string Source, Guid EmployeeId,
    ExceptionStatus Status, Guid DecidedBy, string? Note, DateTimeOffset OccurredAt) : IDomainEvent;
