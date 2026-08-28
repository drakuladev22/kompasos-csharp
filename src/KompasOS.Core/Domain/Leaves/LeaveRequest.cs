using System;
using System.Collections.Generic;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Domain.Leaves;

// ---------------------------------------------------------------------------
// SPEC bölmə 4 — 3-STEP LEAVE VERIFICATION aqreqatı.
// Python `domain/entities/leave_request.py` (675 sətir) → C# kompakt köçürməsi.
//
// VƏZİYYƏT MAŞINI:
//   [STEP 1: İcazə İstəyirəm]  (yalnız 🟢 Mağazada statusundan)
//        ↓
//   🔵 OUTSIDE
//        ↓ [STEP 2: Mən Qayıtdım]  (düymə yalnız 🔵 halında görünür)
//   🟡 PendingReturnVerification
//        ↓                    ↓
//   [STEP 3A: Təsdiqlə]  [45 dəq timeout]
//        ↓                    ↓
//   ✅ Verified          ⚠️ TimeoutEscalated → HR_Admin/CEO manual
//
// ANTI-FRAUD:
//   * RequestedTime YALNIZ STEP 1-də NTP-yə qarşı yoxlanılmış vaxtla yazılır və HEÇ VAXT dəyişmir.
//   * Cərimə YALNIZ təsdiqlənmiş FAKTİKİ qayıdışdır — operator klik anına YOX (M-3).
//   * Timeout-dan sonra Store Manager təsdiq EDƏ BİLMƏZ (dual-control tiering).
// ---------------------------------------------------------------------------

/// <summary>SPEC bölmə 4 — İcazə sorğusu aqreqatı.</summary>
public sealed class LeaveRequest : AggregateRoot
{
    /// <summary>Timeout-dan sonra manual həll edə bilən rollar.
    /// Store Manager QƏSDƏN YOXDUR (dual-control tiering).</summary>
    public static readonly IReadOnlySet<SystemRole> TimeoutResolverRoles =
        new HashSet<SystemRole> { SystemRole.Root, SystemRole.Ceo, SystemRole.HrAdmin };

    /// <summary>30+ dəqiqəlik override → dual-control (bölmə 4 validasiya qaydası 4). Defolt.</summary>
    public const int DefaultDualControlThresholdMinutes = 30;

    private LeaveRequest(
        Guid id, Guid tenantId, Guid employeeId, Guid storeId,
        DateTimeOffset requestedTime, Guid? leaveTypeId, int allowanceMinutes, bool ntpVerified)
    {
        Id = id;
        TenantId = tenantId;
        EmployeeId = employeeId;
        StoreId = storeId;
        RequestedTime = requestedTime;
        LeaveTypeId = leaveTypeId;
        AllowanceMinutes = allowanceMinutes;
        NtpVerified = ntpVerified;
        Status = LeaveStatus.Outside;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid EmployeeId { get; }
    public Guid StoreId { get; }
    public Guid? LeaveTypeId { get; }
    public int AllowanceMinutes { get; }

    /// <summary>STEP 1-in rəqəmsal möhürü — DƏYİŞMƏZ.</summary>
    public DateTimeOffset RequestedTime { get; }
    public bool NtpVerified { get; }

    public LeaveStatus Status { get; private set; }
    public DateTimeOffset? ReturnClaimedTime { get; private set; }
    public DateTimeOffset? ActualReturnTime { get; private set; }
    public DateTimeOffset? VerifiedAt { get; private set; }
    public Guid? VerifiedBy { get; private set; }
    public DateTimeOffset? EscalatedAt { get; private set; }
    public ManualOverride? Override { get; private set; }
    public LeavePenalty? Penalty { get; private set; }
    public string? CancellationReason { get; private set; }

    // ------------------------------ STEP 1 ---------------------------------- //

    /// <summary>STEP 1 — [İcazə İstəyirəm]. Yalnız 🟢 Mağazada statusundan mümkündür.</summary>
    public static LeaveRequest Open(
        Guid requestId, Guid tenantId, Guid employeeId, Guid storeId,
        DateTimeOffset requestedTime, bool employeeIsInStore,
        Guid? leaveTypeId = null, int allowanceMinutes = 0, bool ntpVerified = false)
    {
        RequireUtc(requestedTime, nameof(requestedTime));
        if (!employeeIsInStore)
            throw new InvalidOperationException(
                "İcazə yalnız 'Mağazada' statusundan istənilə bilər — işçi hələ günə başlamayıb.");

        var req = new LeaveRequest(requestId, tenantId, employeeId, storeId,
            requestedTime, leaveTypeId, allowanceMinutes, ntpVerified);
        req.RecordEvent(new LeaveRequestedEvent(requestId, tenantId, employeeId, storeId,
            leaveTypeId, requestedTime, ntpVerified, requestedTime));
        return req;
    }

    // ------------------------------ STEP 2 ---------------------------------- //

    /// <summary>STEP 2 — [Mən Qayıtdım]. Status 🟡-ya keçir.</summary>
    public void ClaimReturn(DateTimeOffset claimedAt)
    {
        RequireUtc(claimedAt, nameof(claimedAt));
        RequireStatus(LeaveStatus.Outside, "qayıdış bildirişi");
        if (claimedAt < RequestedTime)
            throw new InvalidOperationException("Qayıdış bildirişi icazə vaxtından əvvəl ola bilməz.");

        ReturnClaimedTime = claimedAt;
        Status = LeaveStatus.PendingReturnVerification;
        RecordEvent(new LeaveReturnClaimedEvent(Id, TenantId, EmployeeId, claimedAt, claimedAt));
    }

    // ------------------------------ STEP 3 ---------------------------------- //

    /// <summary>
    /// STEP 3 Option A — [Təsdiqlə]. Cərimə bazası: qüvvədə olan override → return_claimed_time →
    /// fallback (verifiedAt). Fallback yalnız köhnə/qüsurlu qeyd üçün — normal axında ReturnClaimedTime olur.
    /// </summary>
    public LeavePenalty VerifyReturn(Guid operatorId, DateTimeOffset verifiedAt, DateTimeOffset? actualReturnTime = null)
    {
        RequireUtc(verifiedAt, nameof(verifiedAt));
        RequireVerifiable();

        var actual = actualReturnTime ?? ResolvedReturnTime(fallback: verifiedAt);
        RequireUtc(actual, nameof(actualReturnTime));

        var penalty = LeavePenalty.Calculate(RequestedTime, actual, AllowanceMinutes);

        ActualReturnTime = actual;
        VerifiedAt = verifiedAt;
        VerifiedBy = operatorId;
        Status = LeaveStatus.Verified;
        Penalty = penalty;

        RecordEvent(new LeaveVerifiedEvent(Id, TenantId, EmployeeId, operatorId,
            RequestedTime, actual, penalty.DelayMinutes, penalty.TotalMinutes,
            WasManualOverride: Override is not null, verifiedAt));
        return penalty;
    }

    /// <summary>Faktiki qayıdış zənciri (M-3): əvvəl qüvvədə olan override, sonra claimed, sonra fallback.
    /// Təsdiq gözləyən override HESABA GƏLMİR (<c>IsEffective=false</c>, fail-closed).</summary>
    public DateTimeOffset ResolvedReturnTime(DateTimeOffset fallback)
    {
        if (Override is { IsEffective: true } o) return o.OverriddenTime;
        if (ReturnClaimedTime is DateTimeOffset claimed) return claimed;
        return fallback;
    }

    /// <summary>STEP 3 Option B — [Vaxtı Əllə Təyin Et]. Dörd validasiya qaydası (bölmə 4).</summary>
    public ManualOverride ApplyManualOverride(
        Guid operatorId, DateTimeOffset overriddenTime, DateTimeOffset systemTime, string reason,
        int dualControlThresholdMinutes = DefaultDualControlThresholdMinutes)
    {
        RequireUtc(overriddenTime, nameof(overriddenTime));
        RequireUtc(systemTime, nameof(systemTime));
        RequireVerifiable();

        // (1) sorğu vaxtından əvvəl olma
        if (overriddenTime < RequestedTime)
            throw new InvalidOperationException("Override vaxtı sorğu vaxtından əvvəl ola bilməz.");
        // (2) gələcək vaxt
        if (overriddenTime > systemTime)
            throw new InvalidOperationException("Gələcək vaxt qəbul edilmir.");
        // (3) səbəb — ManualOverride konstruktoru daxildə yoxlayır (min 10 simvol),
        // amma dual-control yoxdursa override yaradılmadan öncə burada dərhal
        // yoxlayaq (ManualOverride öz Reject-də uzunluq yoxlayır, konstruktor yoxlamır).
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < ManualOverride.MinReasonLength)
            throw new InvalidOperationException(
                $"Override səbəbi minimum {ManualOverride.MinReasonLength} simvol olmalıdır.");
        // (4) 30+ dəqiqə → dual-control
        var deltaMinutes = (int)Math.Abs((systemTime - overriddenTime).TotalMinutes);
        var requiresDualControl = deltaMinutes >= dualControlThresholdMinutes;

        var over = new ManualOverride(operatorId, systemTime, overriddenTime, cleaned,
            deltaMinutes, requiresDualControl);
        Override = over;

        RecordEvent(new ManualTimeOverrideEvent(Id, TenantId, EmployeeId, operatorId,
            systemTime, overriddenTime, deltaMinutes, cleaned, requiresDualControl, systemTime));
        return over;
    }

    /// <summary>Dual-control ikinci təsdiqi. Artıq təsdiqlənmiş icazəyə TƏTBİQ EDİLMİR (M-5) —
    /// cərimə artıq yazılıb; işçinin yolu 72-saatlıq etirazdır.</summary>
    public void ApproveOverride(Guid approverId, DateTimeOffset approvedAt)
    {
        var over = Override ?? throw new InvalidOperationException(
            "Təsdiqlənəcək override yoxdur.");
        if (Status == LeaveStatus.Verified)
            throw new InvalidOperationException(
                "İcazə artıq təsdiqlənib — vaxt düzəlişi geriyə dönük tətbiq edilmir.");
        over.Approve(approverId, approvedAt);
    }

    /// <summary>Dual-control «yox» cavabı (M-5). Rədd edilmiş override SİLİNMİR — audit üçün qalır.</summary>
    public void RejectOverride(Guid approverId, DateTimeOffset rejectedAt, string reason)
    {
        var over = Override ?? throw new InvalidOperationException("Təsdiqlənəcək override yoxdur.");
        over.Reject(approverId, rejectedAt, reason);
    }

    /// <summary>Təsdiqsiz qalmış override-i LƏĞV edir (planlaşdırılmış iş, M-5).
    /// Sükutla təsdiq YOX — sorğu ləğv olunur, orijinal vaxt qüvvədə qalır (fail-closed).</summary>
    public bool ExpireOverride(DateTimeOffset now, int timeoutMinutes)
    {
        RequireUtc(now, nameof(now));
        if (Override is not { IsPendingApproval: true } over) return false;
        var waiting = over.WaitingMinutes(now);
        if (waiting < timeoutMinutes) return false;
        over.ExpireAsRejected(now, waiting, timeoutMinutes);
        return true;
    }

    // ----------------------------- TIMEOUT ---------------------------------- //

    /// <summary>45 dəqiqəlik STEP 2 timeout eskalasiyası.</summary>
    /// <returns>Eskalasiya BU çağırışda baş verdisə <c>true</c> (təkrar bildiriş yox).</returns>
    public bool EscalateTimeout(DateTimeOffset now, int timeoutMinutes = 45)
    {
        RequireUtc(now, nameof(now));
        if (Status != LeaveStatus.PendingReturnVerification) return false;
        if (EscalatedAt is not null) return false;
        if (ReturnClaimedTime is null) return false;

        var waiting = (int)((now - ReturnClaimedTime.Value).TotalMinutes);
        if (waiting < timeoutMinutes) return false;

        EscalatedAt = now;
        Status = LeaveStatus.TimeoutEscalated;
        RecordEvent(new LeaveVerificationTimeoutEscalatedEvent(
            Id, TenantId, EmployeeId, StoreId, waiting, now));
        return true;
    }

    /// <summary>Timeout-dan sonra kim manual həll edə bilər (bölmə 4 dual-control tiering).</summary>
    public static void AssertCanResolveTimeout(SystemRole role)
    {
        if (!TimeoutResolverRoles.Contains(role))
            throw new UnauthorizedAccessException(
                $"'{role}' rolu timeout-a düşmüş icazəni həll edə bilməz — " +
                "yalnız HR_Admin/CEO/Root (dual-control tiering, bölmə 4).");
    }

    // ------------------------------ köməkçi --------------------------------- //

    /// <summary>İcazəni ləğv edir (məs. işçi səhvən açıb). Təsdiqlənmiş icazə ləğv edilmir.</summary>
    public void Cancel(string reason)
    {
        if (Status == LeaveStatus.Verified)
            throw new InvalidOperationException("Təsdiqlənmiş icazə ləğv edilə bilməz.");
        Status = LeaveStatus.Cancelled;
        CancellationReason = reason;
    }

    private void RequireStatus(LeaveStatus expected, string action)
    {
        if (Status != expected)
            throw new InvalidOperationException(
                $"'{action}' üçün status '{expected}' olmalıdır, cari: '{Status}'.");
    }

    private void RequireVerifiable()
    {
        if (Status is not (LeaveStatus.PendingReturnVerification or LeaveStatus.TimeoutEscalated))
            throw new InvalidOperationException(
                $"Təsdiq/override üçün status 🟡/⚠️ olmalıdır, cari: '{Status}'.");
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

// --------------------------- Domen hadisələri ------------------------------ //

public sealed record LeaveRequestedEvent(
    Guid LeaveRequestId, Guid TenantId, Guid EmployeeId, Guid StoreId,
    Guid? LeaveTypeId, DateTimeOffset RequestedTime, bool NtpVerified,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record LeaveReturnClaimedEvent(
    Guid LeaveRequestId, Guid TenantId, Guid EmployeeId, DateTimeOffset ClaimedAt,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record LeaveVerifiedEvent(
    Guid LeaveRequestId, Guid TenantId, Guid EmployeeId, Guid OperatorId,
    DateTimeOffset RequestedTime, DateTimeOffset VerifiedActualTime,
    int DelayMinutes, int TotalMinutes, bool WasManualOverride,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record ManualTimeOverrideEvent(
    Guid LeaveRequestId, Guid TenantId, Guid EmployeeId, Guid OperatorId,
    DateTimeOffset SystemTime, DateTimeOffset OverriddenTime,
    int DeltaMinutes, string Reason, bool RequiresDualControl,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record LeaveVerificationTimeoutEscalatedEvent(
    Guid LeaveRequestId, Guid TenantId, Guid EmployeeId, Guid StoreId,
    int WaitingMinutes, DateTimeOffset OccurredAt) : IDomainEvent;
