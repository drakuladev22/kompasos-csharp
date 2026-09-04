using System;

namespace KompasOS.Core.Domain.Shifts;

/// <summary>SPEC bölmə 3 — <c>shift_swap_status</c> DB enum-u ilə eynidir.</summary>
public enum SwapStatus
{
    PendingApproval = 0,
    Approved = 1,
    Rejected = 2,
}

public static class SwapStatusExtensions
{
    public static bool IsDecided(this SwapStatus s) => s != SwapStatus.PendingApproval;
}

/// <summary>
/// SPEC bölmə 3 — İşçinin göndərdiyi növbə dəyişmə sorğusu.
/// <para>
/// <b>Sorğu təqvimə TOXUNMUR:</b> təsdiqə qədər <see cref="ShiftAssignment"/> dəyişmir —
/// əks halda işçi «sorğu göndərdim, sabah gəlmirəm» deyə bilərdi. Təsdiqdən sonra
/// çağıran tərəf Shift Matrix-i yeniləyir.
/// </para>
/// <para>
/// <b>Store Manager TƏSDİQ ETMİR:</b> yalnız <see cref="AttachManagerNote"/> ilə HR-a tövsiyə
/// yazır. Statusun burada toxunulmaz qalması həmin qaydanın struktur zəmanətidir.
/// </para>
/// </summary>
public sealed class ShiftSwapRequest : AggregateRoot
{
    /// <summary>DB CHECK: <c>char_length(trim(reason)) >= 5</c>.</summary>
    public const int MinSwapReasonLength = 5;
    /// <summary>Rədd/təsdiq izahı — cərimə ləğvi ilə eyni minimum.</summary>
    public const int MinDecisionReasonLength = 10;

    public ShiftSwapRequest(
        Guid requestId, Guid tenantId, Guid employeeId, DateOnly targetDate,
        string reason, DateTimeOffset createdAt,
        Guid? requestedModeId = null, Guid? storeId = null)
    {
        RequireUtc(createdAt, nameof(createdAt));
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinSwapReasonLength)
            throw new InvalidOperationException(
                $"Sorğu səbəbi minimum {MinSwapReasonLength} simvol olmalıdır.");

        Id = requestId;
        TenantId = tenantId;
        EmployeeId = employeeId;
        StoreId = storeId;
        TargetDate = targetDate;
        RequestedModeId = requestedModeId;
        Reason = cleaned;
        CreatedAt = createdAt;
        Status = SwapStatus.PendingApproval;

        RecordEvent(new ShiftSwapRequestedEvent(
            requestId, tenantId, employeeId, targetDate, cleaned, createdAt));
    }

    /// <summary>
    /// DB sətrindən BƏRPA (hidrasiya) — <c>Fine.Reconstitute</c> ilə eyni naxış.
    /// <para>
    /// <b>Qərar metodlarından KEÇMİR:</b> <see cref="Approve"/>/<see cref="Reject"/> hər çağırışda
    /// <c>ShiftSwapDecidedEvent</c> yazır və «artıq qərar alıb» yoxlamasına ilişərdi. Konstruktorun
    /// yazdığı <c>ShiftSwapRequestedEvent</c> <see cref="AggregateRoot.DiscardEvents"/> ilə atılır —
    /// bərpa «yeni sorğu göndərildi» demək deyil.
    /// </para>
    /// </summary>
    public static ShiftSwapRequest Reconstitute(
        Guid requestId, Guid tenantId, Guid employeeId, DateOnly targetDate,
        string reason, DateTimeOffset createdAt,
        Guid? requestedModeId, Guid? storeId,
        SwapStatus status,
        string? managerNote, Guid? managerId,
        Guid? decidedBy, string? decisionReason, DateTimeOffset? decidedAt)
    {
        var req = new ShiftSwapRequest(
            requestId, tenantId, employeeId, targetDate, reason, createdAt, requestedModeId, storeId);
        req.DiscardEvents();
        req.Status = status;
        req.ManagerNote = managerNote;
        req.ManagerId = managerId;
        req.DecidedBy = decidedBy;
        req.DecisionReason = decisionReason;
        req.DecidedAt = decidedAt;
        return req;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid EmployeeId { get; }
    public Guid? StoreId { get; }
    public DateOnly TargetDate { get; }
    public Guid? RequestedModeId { get; }
    public string Reason { get; }
    public DateTimeOffset CreatedAt { get; }

    public SwapStatus Status { get; private set; }
    public string? ManagerNote { get; private set; }
    public Guid? ManagerId { get; private set; }
    public Guid? DecidedBy { get; private set; }
    public string? DecisionReason { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }

    /// <summary>Store Manager tövsiyəsi — STATUSU DƏYİŞMİR (bölmə 3).</summary>
    public void AttachManagerNote(Guid managerId, string note)
    {
        RequirePending("Qərar verilmiş sorğuya qeyd əlavə edilə bilməz.");
        var cleaned = (note ?? string.Empty).Trim();
        if (cleaned.Length == 0)
            throw new InvalidOperationException("Menecer qeydi boş ola bilməz.");
        ManagerNote = cleaned;
        ManagerId = managerId;
    }

    /// <summary>Təsdiq — çağıran ardınca Shift Matrix-i yeniləyir.</summary>
    public void Approve(Guid approverId, DateTimeOffset decidedAt) =>
        Decide(approved: true, approverId, decidedAt, reason: null);

    /// <summary>Rədd — səbəb MƏCBURİDİR (işçiyə bildirişdə göstərilir).</summary>
    public void Reject(Guid approverId, DateTimeOffset decidedAt, string reason)
    {
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinDecisionReasonLength)
            throw new InvalidOperationException(
                $"Rədd səbəbi minimum {MinDecisionReasonLength} simvol olmalıdır.");
        Decide(approved: false, approverId, decidedAt, reason: cleaned);
    }

    private void Decide(bool approved, Guid approverId, DateTimeOffset decidedAt, string? reason)
    {
        RequireUtc(decidedAt, nameof(decidedAt));
        RequirePending("Bu sorğu artıq qərar alıb.");
        if (approverId == EmployeeId)
            // Vəzifə ayrılığı: işçi öz sorğusuna özü qərar verə bilməz.
            throw new InvalidOperationException(
                "İşçi öz növbə dəyişmə sorğusuna özü qərar verə bilməz.");

        Status = approved ? SwapStatus.Approved : SwapStatus.Rejected;
        DecidedBy = approverId;
        DecidedAt = decidedAt;
        DecisionReason = reason;

        RecordEvent(new ShiftSwapDecidedEvent(
            Id, TenantId, EmployeeId, approverId, approved, reason, decidedAt));
    }

    private void RequirePending(string message)
    {
        if (Status.IsDecided())
            throw new InvalidOperationException(message);
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

public sealed record ShiftSwapRequestedEvent(
    Guid RequestId, Guid TenantId, Guid EmployeeId,
    DateOnly TargetDate, string Reason, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record ShiftSwapDecidedEvent(
    Guid RequestId, Guid TenantId, Guid EmployeeId, Guid ApproverId,
    bool Approved, string? Reason, DateTimeOffset OccurredAt) : IDomainEvent;
