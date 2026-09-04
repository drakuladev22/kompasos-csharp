using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace KompasOS.Core.Domain.Tasks;

/// <summary>SPEC bölmə 6 — <c>tasks.status</c> DB enum-u ilə eynidır.</summary>
public enum TaskStatus
{
    Open = 0,
    EvidenceSubmitted = 1,
    Approved = 2,
    Rejected = 3,
    Overdue = 4,
    Cancelled = 5,
}

public enum TaskPriority { Low = 0, Normal = 1, High = 2 }

/// <summary>SPEC v2 Faza 4.2 — Tapşırığın MƏNBƏYİ.</summary>
public enum TaskSource
{
    /// <summary>Menecer tərəfindən verilib.</summary>
    Assigned = 0,
    /// <summary>İşçi ÖZÜNÜ təyin edir (self-correction) — assignee = assignedBy.</summary>
    EmployeeSelfCorrection = 1,
}

public static class TaskStatusExtensions
{
    public static bool IsTerminal(this TaskStatus s) =>
        s is TaskStatus.Approved or TaskStatus.Cancelled;
    public static bool IsOutstanding(this TaskStatus s) => !s.IsTerminal();
    public static bool AcceptsEvidence(this TaskStatus s) =>
        s is TaskStatus.Open or TaskStatus.Rejected or TaskStatus.Overdue;
}

/// <summary>
/// SPEC bölmə 6 — Tapşırıq aqreqatı (Python <c>task.py</c> köçürməsi).
/// <para>Vəziyyət maşını: Open → EvidenceSubmitted → Approved / Rejected → (Rejected re-submit) → Approved.
/// Overdue-dan yenidən EvidenceSubmitted-ə qayıda bilər. Approved və Cancelled TERMİNALDIR.</para>
/// <para>
/// <b>İki ayrı səlahiyyət:</b> <c>can_assign_tasks</c> və <c>can_approve_task_evidence</c>
/// AYRICA flag-lərdir; tapşırığı verən şəxs öz sübutunu təsdiqləyə bilməz. Entity səlahiyyəti
/// yoxlamır, amma <see cref="AssignedBy"/> və <see cref="ReviewedBy"/> sahələrini ayrı saxlayır.
/// </para>
/// <para>
/// <b>Self-correction istisnası:</b> <see cref="TaskSource.EmployeeSelfCorrection"/>-də
/// <see cref="AssigneeId"/> == <see cref="AssignedBy"/> — «işçi öz uyğunsuzluğunu özü həll edə bilməz»
/// qadağası <see cref="Approve"/>/<see cref="Reject"/> içindəki self-review yoxlaması ilə tətbiq olunur.
/// </para>
/// </summary>
public sealed class TaskItem : AggregateRoot
{
    public const int MinTitleLength = 3;
    public const int MaxTitleLength = 200;
    public const int MinRejectionReasonLength = 10;

    public TaskItem(
        Guid taskId, Guid tenantId, string title,
        Guid assigneeId, Guid assignedBy,
        DateTimeOffset deadline, DateTimeOffset createdAt,
        string description = "",
        TaskPriority priority = TaskPriority.Normal,
        Guid? storeId = null,
        bool requiresEvidence = true,
        TaskSource source = TaskSource.Assigned)
    {
        RequireUtc(deadline, nameof(deadline));
        RequireUtc(createdAt, nameof(createdAt));

        var cleaned = (title ?? string.Empty).Trim();
        if (cleaned.Length < MinTitleLength)
            throw new InvalidOperationException($"Tapşırıq başlığı minimum {MinTitleLength} simvol olmalıdır.");
        if (cleaned.Length > MaxTitleLength)
            throw new InvalidOperationException($"Tapşırıq başlığı maksimum {MaxTitleLength} simvol ola bilər.");
        if (deadline <= createdAt)
            throw new InvalidOperationException(
                "Son tarix yaradılma anından sonra olmalıdır — keçmişə tapşırıq təyin etmək dərhal eskalasiya yaradardı.");

        Id = taskId;
        TenantId = tenantId;
        Title = cleaned;
        Description = (description ?? string.Empty).Trim();
        AssigneeId = assigneeId;
        AssignedBy = assignedBy;
        Deadline = deadline;
        CreatedAt = createdAt;
        Priority = priority;
        StoreId = storeId;
        RequiresEvidence = requiresEvidence;
        Source = source;
        Status = TaskStatus.Open;
        _evidenceUrls = new List<string>();

        RecordEvent(new TaskAssignedEvent(taskId, tenantId, assigneeId, assignedBy, deadline, createdAt));
    }

    /// <summary>
    /// HİDRASİYA konstruktoru — YARATMA yoxlamaları TƏTBİQ OLUNMUR.
    /// <para>
    /// <b>Niyə ictimai konstruktordan keçmir</b> (<c>ShiftSwapRequest.Reconstitute</c> keçdiyi
    /// halda): oradakı invariantların hamısının DB tərəfində CHECK qarşılığı var, buradakıların
    /// isə YOXDUR — <c>kompasos.tasks.title</c> adi <c>text</c>-dir (200 simvol həddi yalnız
    /// C# tərəfdədir) və <c>deadline &gt; created_at</c> üçün heç bir constraint qoyulmayıb.
    /// Bərpa həmin yoxlamalara ilişsəydi, köhnə/kənar yazıcının qoyduğu BİR sətir işçinin
    /// «Tapşırıqlar» kartını tamamilə çökdürərdi — halbuki bu, oxunun deyil, yazmanın qüsurudur.
    /// Yazma yolu (<see cref="TaskItem(Guid, Guid, string, Guid, Guid, DateTimeOffset, DateTimeOffset, string, TaskPriority, Guid?, bool, TaskSource)"/>)
    /// bütün yoxlamaları saxlayır.
    /// </para>
    /// </summary>
    private TaskItem(
        Guid taskId, Guid tenantId, string title, string description,
        Guid assigneeId, Guid assignedBy, DateTimeOffset deadline, DateTimeOffset createdAt,
        TaskPriority priority, Guid? storeId, bool requiresEvidence, TaskSource source)
    {
        Id = taskId;
        TenantId = tenantId;
        Title = title ?? string.Empty;
        Description = description ?? string.Empty;
        AssigneeId = assigneeId;
        AssignedBy = assignedBy;
        Deadline = deadline;
        CreatedAt = createdAt;
        Priority = priority;
        StoreId = storeId;
        RequiresEvidence = requiresEvidence;
        Source = source;
        Status = TaskStatus.Open;
        _evidenceUrls = new List<string>();
    }

    /// <summary>
    /// DB sətrindən BƏRPA. Vəziyyət metodlarından (<see cref="SubmitEvidence"/>,
    /// <see cref="Approve"/>, <see cref="Reject"/>) KEÇMİR: onlar hadisə yazır və vəziyyət
    /// maşınının keçid şərtlərini tələb edir — bərpa isə artıq baş vermiş nəticəni yerinə qoyur.
    /// Hadisə yaradılmır, ona görə <c>DiscardEvents</c> çağırışına da ehtiyac yoxdur.
    /// </summary>
    public static TaskItem Reconstitute(
        Guid taskId, Guid tenantId, string title, string description,
        Guid assigneeId, Guid assignedBy, DateTimeOffset deadline, DateTimeOffset createdAt,
        TaskPriority priority, Guid? storeId, bool requiresEvidence, TaskSource source,
        TaskStatus status, IEnumerable<string>? evidenceUrls,
        DateTimeOffset? submittedAt, Guid? reviewedBy, DateTimeOffset? reviewedAt,
        string? rejectionReason, DateTimeOffset? completedAt, DateTimeOffset? cancelledAt,
        DateTimeOffset? escalatedAt)
    {
        var task = new TaskItem(
            taskId, tenantId, title, description, assigneeId, assignedBy,
            deadline, createdAt, priority, storeId, requiresEvidence, source);
        task.Status = status;
        if (evidenceUrls is not null) task._evidenceUrls.AddRange(evidenceUrls);
        task.SubmittedAt = submittedAt;
        task.ReviewedBy = reviewedBy;
        task.ReviewedAt = reviewedAt;
        task.RejectionReason = rejectionReason;
        task.CompletedAt = completedAt;
        task.CancelledAt = cancelledAt;
        task.EscalatedAt = escalatedAt;
        return task;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public string Title { get; }
    public string Description { get; }
    public Guid AssigneeId { get; }
    public Guid AssignedBy { get; }
    public DateTimeOffset Deadline { get; }
    public DateTimeOffset CreatedAt { get; }
    public TaskPriority Priority { get; }
    public Guid? StoreId { get; }
    public bool RequiresEvidence { get; }
    public TaskSource Source { get; }

    public TaskStatus Status { get; private set; }

    private readonly List<string> _evidenceUrls;
    public IReadOnlyList<string> EvidenceUrls => new ReadOnlyCollection<string>(_evidenceUrls);

    public DateTimeOffset? SubmittedAt { get; private set; }
    public Guid? ReviewedBy { get; private set; }
    public DateTimeOffset? ReviewedAt { get; private set; }
    public string? RejectionReason { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    /// <summary>Eskalasiya BİR DƏFƏ göndərilir — təkrar bildirişin qarşısını alır.</summary>
    public DateTimeOffset? EscalatedAt { get; private set; }

    // ─────────────────────────── SÜBUT YÜKLƏMƏ ─────────────────────────── //

    public void SubmitEvidence(IEnumerable<string> evidenceUrls, DateTimeOffset submittedAt)
    {
        RequireUtc(submittedAt, nameof(submittedAt));
        if (!Status.AcceptsEvidence())
            throw new InvalidOperationException(
                $"Bu vəziyyətdə sübut göndərilə bilməz, cari status: {Status}.");

        var cleaned = new List<string>();
        foreach (var url in evidenceUrls ?? Array.Empty<string>())
        {
            var trimmed = (url ?? string.Empty).Trim();
            if (trimmed.Length > 0) cleaned.Add(trimmed);
        }
        if (RequiresEvidence && cleaned.Count == 0)
            throw new InvalidOperationException("Bu tapşırıq üçün sübut MƏCBURİDİR.");

        Status = TaskStatus.EvidenceSubmitted;
        _evidenceUrls.Clear();
        _evidenceUrls.AddRange(cleaned);
        SubmittedAt = submittedAt;
        // Yeni cəhd — köhnə rədd səbəbi qalırsa ekranda yanlış görünərdi.
        RejectionReason = null;

        RecordEvent(new TaskEvidenceSubmittedEvent(
            Id, TenantId, AssigneeId, cleaned.Count, submittedAt));
    }

    // ─────────────────────────── NƏZƏRDƏN KEÇİRMƏ ─────────────────────────── //

    public void Approve(Guid reviewerId, DateTimeOffset reviewedAt)
    {
        RequireUtc(reviewedAt, nameof(reviewedAt));
        RequireAwaitingReview();
        RequireNotSelfReview(reviewerId);

        Status = TaskStatus.Approved;
        ReviewedBy = reviewerId;
        ReviewedAt = reviewedAt;
        CompletedAt = reviewedAt;
        RejectionReason = null;

        RecordEvent(new TaskEvidenceReviewedEvent(
            Id, TenantId, reviewerId, Approved: true, Reason: null, reviewedAt));
    }

    public void Reject(Guid reviewerId, DateTimeOffset reviewedAt, string reason)
    {
        RequireUtc(reviewedAt, nameof(reviewedAt));
        RequireAwaitingReview();
        RequireNotSelfReview(reviewerId);

        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinRejectionReasonLength)
            throw new InvalidOperationException(
                $"Rədd səbəbi minimum {MinRejectionReasonLength} simvol olmalıdır.");

        Status = TaskStatus.Rejected;
        ReviewedBy = reviewerId;
        ReviewedAt = reviewedAt;
        RejectionReason = cleaned;
        // Sübut SİLİNMİR — nəyin rədd edildiyi auditdə görünməlidir.

        RecordEvent(new TaskEvidenceReviewedEvent(
            Id, TenantId, reviewerId, Approved: false, Reason: cleaned, reviewedAt));
    }

    public void Cancel(Guid cancelledBy, DateTimeOffset cancelledAt)
    {
        RequireUtc(cancelledAt, nameof(cancelledAt));
        if (Status.IsTerminal())
            throw new InvalidOperationException(
                $"Bağlanmış tapşırıq ləğv edilə bilməz, cari status: {Status}.");
        Status = TaskStatus.Cancelled;
        CancelledAt = cancelledAt;
        ReviewedBy = cancelledBy;
    }

    private void RequireAwaitingReview()
    {
        if (Status != TaskStatus.EvidenceSubmitted)
            throw new InvalidOperationException(
                $"Yalnız nəzərdən keçirmə gözləyən tapşırıq üçün qərar verilə bilər, cari status: {Status}.");
    }

    private void RequireNotSelfReview(Guid reviewerId)
    {
        // Self-correction case-də assignee = assignedBy; yoxlama məhz burada işə düşür.
        if (reviewerId == AssigneeId)
            throw new InvalidOperationException(
                "İcraçı öz tapşırığının sübutunu özü təsdiqləyə/rədd edə bilməz.");
    }

    // ─────────────────────────── ESKALASİYA ─────────────────────────── //

    public bool IsOverdue(DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        return Status.IsOutstanding() && now > Deadline;
    }

    /// <summary>Gecikmə İCRAÇIYA aiddirmi. EvidenceSubmitted-də YOX: işçi öz işini görüb,
    /// gözləyən tərəf təsdiqləyəndir.</summary>
    private bool BlamesAssignee => Status != TaskStatus.EvidenceSubmitted;

    public int OverdueMinutes(DateTimeOffset now)
    {
        if (!IsOverdue(now)) return 0;
        return (int)((now - Deadline).TotalMinutes);
    }

    public bool NeedsEscalation(DateTimeOffset now) => IsOverdue(now) && EscalatedAt is null;

    /// <summary>Eskalasiya hadisəsini yazır. Təkrar çağırış istisna atmır — sadəcə heç nə etmir.</summary>
    public void Escalate(DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        if (!NeedsEscalation(now)) return;

        var overdueMinutes = OverdueMinutes(now);
        EscalatedAt = now;
        if (BlamesAssignee) Status = TaskStatus.Overdue;

        RecordEvent(new TaskDeadlineEscalatedEvent(
            Id, TenantId, AssigneeId, AssignedBy, overdueMinutes, now));
    }

    public string StatusLabelAz => Status switch
    {
        TaskStatus.Open => "Açıq",
        TaskStatus.EvidenceSubmitted => "Təsdiq gözləyir",
        TaskStatus.Approved => "Tamamlandı",
        TaskStatus.Rejected => "Rədd edildi — yenidən göndərin",
        TaskStatus.Overdue => "Vaxtı keçib",
        TaskStatus.Cancelled => "Ləğv edildi",
        _ => Status.ToString(),
    };

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

public sealed record TaskAssignedEvent(
    Guid TaskId, Guid TenantId, Guid AssigneeId, Guid AssignedBy,
    DateTimeOffset Deadline, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record TaskEvidenceSubmittedEvent(
    Guid TaskId, Guid TenantId, Guid AssigneeId, int EvidenceCount,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record TaskEvidenceReviewedEvent(
    Guid TaskId, Guid TenantId, Guid ReviewerId, bool Approved,
    string? Reason, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record TaskDeadlineEscalatedEvent(
    Guid TaskId, Guid TenantId, Guid AssigneeId, Guid AssignedBy,
    int OverdueMinutes, DateTimeOffset OccurredAt) : IDomainEvent;
