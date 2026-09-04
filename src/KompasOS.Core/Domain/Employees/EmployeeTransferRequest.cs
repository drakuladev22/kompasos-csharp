using System;

namespace KompasOS.Core.Domain.Employees;

/// <summary>SPEC v2 Faza 3.3 — <c>employee_transfer_status</c> DB enum-u ilə eyni.</summary>
public enum TransferStatus
{
    PendingApproval = 0,
    Approved = 1,
    Rejected = 2,
}

public static class TransferStatusExtensions
{
    public static bool IsDecided(this TransferStatus s) => s != TransferStatus.PendingApproval;
}

/// <summary>
/// SPEC v2 Faza 3.3 — Filiallar-arası daimi köçürmə sorğusu (Python <c>employee_transfer.py</c> köçürməsi).
/// <para>
/// <b>ShiftSwapRequest ilə qarışdırılmır:</b> ShiftSwap BİR GÜNLÜK rejim dəyişikliyidir (Store Manager
/// yalnız tövsiyə yazır). Transfer isə <c>employees.store_id</c>-nin DAİMİ dəyişikliyidir; HR_Admin
/// təsdiq edir. Struktur təkrarlanır, aqreqat özü YOX.
/// </para>
/// <para>
/// <b><see cref="Withdraw"/> AYRICA metoddur:</b> can_approve_transfer_request DEADLOCK_CRITICAL_FLAGS-dədir —
/// sonuncu təsdiqçi itsə də sorğu ƏBƏDİ açıq QALMIR. Vəzifə ayrılığı qadağasının istisnasıdır:
/// «kiməsə qərar vermək» deyil, «öz tələbindən əl çəkmək». DB-də ayrıca WITHDRAWN dəyəri YOXDUR —
/// sorğu REJECTED-ə keçir, <see cref="IsWithdrawn"/> onu menecerin rəddindən ayırd edir.
/// </para>
/// </summary>
public sealed class EmployeeTransferRequest : AggregateRoot
{
    public const int MinReasonLength = 5;
    public const int MinDecisionReasonLength = 10;

    public EmployeeTransferRequest(
        Guid requestId, Guid tenantId, Guid employeeId,
        Guid fromStoreId, Guid toStoreId,
        string reason, Guid requestedBy, DateTimeOffset createdAt,
        DateOnly? effectiveDate = null)
    {
        RequireUtc(createdAt, nameof(createdAt));
        if (fromStoreId == toStoreId)
            throw new InvalidOperationException(
                "Köçürmə sorğusunda mənbə və hədəf mağaza eyni ola bilməz.");
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinReasonLength)
            throw new InvalidOperationException(
                $"Sorğu səbəbi minimum {MinReasonLength} simvol olmalıdır.");

        Id = requestId;
        TenantId = tenantId;
        EmployeeId = employeeId;
        FromStoreId = fromStoreId;
        ToStoreId = toStoreId;
        Reason = cleaned;
        RequestedBy = requestedBy;
        EffectiveDate = effectiveDate;
        CreatedAt = createdAt;
        Status = TransferStatus.PendingApproval;

        RecordEvent(new TransferRequestedEvent(
            requestId, tenantId, employeeId, fromStoreId, toStoreId, cleaned, createdAt));
    }

    /// <summary>
    /// DB sətrindən BƏRPA (hidrasiya) — <c>ShiftSwapRequest.Reconstitute</c> ilə eyni naxış.
    /// <para>
    /// <b>Qərar metodlarından KEÇMİR:</b> <see cref="Approve"/>/<see cref="Reject"/>/<see cref="Withdraw"/>
    /// hər çağırışda <c>TransferDecidedEvent</c> yazır və «artıq qərar alıb» yoxlamasına ilişərdi.
    /// Bundan başqa <see cref="Reject"/> səbəbin ən azı 10 simvol olmasını tələb edir — köhnə
    /// yazıcının qoyduğu qısa səbəb bütün kartı çökdürərdi. Konstruktorun yazdığı
    /// <c>TransferRequestedEvent</c> <see cref="AggregateRoot.DiscardEvents"/> ilə atılır: bərpa
    /// «yeni sorğu göndərildi» demək deyil.
    /// </para>
    /// <para>
    /// <b>Konstruktorun yoxlamaları QALIR</b> (səbəb uzunluğu, mənbə≠hədəf) — hər ikisinin DB
    /// tərəfində CHECK qarşılığı var (<c>employee_transfer_requests_reason_check</c>,
    /// <c>chk_transfer_different_store</c>), yəni bu yoldan keçən sətir onsuz da qaydaya uyğundur.
    /// </para>
    /// </summary>
    public static EmployeeTransferRequest Reconstitute(
        Guid requestId, Guid tenantId, Guid employeeId,
        Guid fromStoreId, Guid toStoreId, string reason, Guid requestedBy,
        DateTimeOffset createdAt, DateOnly? effectiveDate,
        TransferStatus status, Guid? decidedBy, string? decisionReason, DateTimeOffset? decidedAt)
    {
        var request = new EmployeeTransferRequest(
            requestId, tenantId, employeeId, fromStoreId, toStoreId,
            reason, requestedBy, createdAt, effectiveDate);
        request.DiscardEvents();
        request.Status = status;
        request.DecidedBy = decidedBy;
        request.DecisionReason = decisionReason;
        request.DecidedAt = decidedAt;
        return request;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid EmployeeId { get; }
    public Guid FromStoreId { get; }
    public Guid ToStoreId { get; }
    public string Reason { get; }
    public Guid RequestedBy { get; }
    public DateOnly? EffectiveDate { get; }
    public DateTimeOffset CreatedAt { get; }

    public TransferStatus Status { get; private set; }
    public Guid? DecidedBy { get; private set; }
    public string? DecisionReason { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }

    /// <summary>REJECTED, LAKİN qərarı verən sorğunu göndərənin ÖZÜdür.
    /// Ekran «HR rədd etdi» və «işçi geri çəkdi» mesajlarını bununla ayırd edir.</summary>
    public bool IsWithdrawn =>
        Status == TransferStatus.Rejected && DecidedBy == RequestedBy;

    // ─────────────────────────── QƏRAR ─────────────────────────── //

    public void Approve(Guid approverId, DateTimeOffset decidedAt) =>
        Decide(approved: true, approverId, decidedAt, reason: null);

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
            throw new InvalidOperationException(
                "İşçi öz köçürmə sorğusunu özü təsdiqləyə/rədd edə bilməz.");
        Status = approved ? TransferStatus.Approved : TransferStatus.Rejected;
        DecidedBy = approverId;
        DecidedAt = decidedAt;
        DecisionReason = reason;

        RecordEvent(new TransferDecidedEvent(
            Id, TenantId, approverId, approved, reason, decidedAt));
    }

    // ─────────────────────────── GERİ ÇƏKMƏ ─────────────────────────── //

    /// <summary>İşçi öz sorğusunu ÖZÜ ləğv edir. Vəzifə ayrılığı qadağasından İSTİSNADIR.</summary>
    public void Withdraw(DateTimeOffset withdrawnAt, string? reason = null)
    {
        RequireUtc(withdrawnAt, nameof(withdrawnAt));
        RequirePending("Bu sorğu artıq qərar alıb — geri çəkilə bilməz.");
        Status = TransferStatus.Rejected;
        DecidedBy = RequestedBy;
        DecidedAt = withdrawnAt;
        DecisionReason = string.IsNullOrWhiteSpace(reason)
            ? "İşçi sorğunu geri çəkdi"
            : reason.Trim();

        RecordEvent(new TransferDecidedEvent(
            Id, TenantId, RequestedBy, Approved: false, DecisionReason, withdrawnAt));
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

public sealed record TransferRequestedEvent(
    Guid RequestId, Guid TenantId, Guid EmployeeId,
    Guid FromStoreId, Guid ToStoreId, string Reason,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record TransferDecidedEvent(
    Guid RequestId, Guid TenantId, Guid ApproverId,
    bool Approved, string? Reason, DateTimeOffset OccurredAt) : IDomainEvent;
