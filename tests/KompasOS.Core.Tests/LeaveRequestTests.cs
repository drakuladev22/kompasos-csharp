using System;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Leaves;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC bölmə 4 — <see cref="LeaveRequest"/> 3-STEP LEAVE VERIFICATION invariantları:
/// STEP 1 giriş qadağası (yalnız Mağazada), RequestedTime dəyişməzliyi, cərimə bazası (M-3),
/// manual override dörd validasiyası, dual-control M-5 üç sonluğu, 45-dəq timeout.
/// </summary>
public class LeaveRequestTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Op = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Op2 = new("55555555-5555-5555-5555-555555555555");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────────────── STEP 1 ─────────────────────────── //

    [Fact]
    public void Open_Blocked_When_Employee_Not_In_Store()
    {
        Assert.Throws<InvalidOperationException>(() => LeaveRequest.Open(
            Guid.NewGuid(), Tenant, Emp, Store, T0, employeeIsInStore: false));
    }

    [Fact]
    public void Open_Requires_Utc_RequestedTime()
    {
        var local = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.FromHours(4));
        Assert.Throws<ArgumentException>(() => LeaveRequest.Open(
            Guid.NewGuid(), Tenant, Emp, Store, local, employeeIsInStore: true));
    }

    [Fact]
    public void Open_Sets_Outside_Status_And_Emits_Event()
    {
        var req = LeaveRequest.Open(Guid.NewGuid(), Tenant, Emp, Store, T0, employeeIsInStore: true);
        Assert.Equal(LeaveStatus.Outside, req.Status);
        Assert.Equal(T0, req.RequestedTime);
        var evt = Assert.IsType<LeaveRequestedEvent>(Assert.Single(req.CollectEvents()));
        Assert.Equal(Emp, evt.EmployeeId);
    }

    // ─────────────────────────── STEP 2 ─────────────────────────── //

    [Fact]
    public void ClaimReturn_Only_From_Outside_And_Not_Before_RequestedTime()
    {
        var req = LeaveRequest.Open(Guid.NewGuid(), Tenant, Emp, Store, T0, employeeIsInStore: true);
        Assert.Throws<InvalidOperationException>(() => req.ClaimReturn(T0.AddMinutes(-1)));

        req.ClaimReturn(T0.AddMinutes(30));
        Assert.Equal(LeaveStatus.PendingReturnVerification, req.Status);
        Assert.Equal(T0.AddMinutes(30), req.ReturnClaimedTime);

        // Təkrar ClaimReturn — status artıq 🟡, ona görə qadağan.
        Assert.Throws<InvalidOperationException>(() => req.ClaimReturn(T0.AddMinutes(31)));
    }

    // ─────────────────────────── STEP 3 — M-3 CƏRİMƏ BAZASI ─────────────────────────── //

    [Fact]
    public void VerifyReturn_Uses_ReturnClaimedTime_Not_VerifiedAt()
    {
        // KRİTİK M-3: cərimə operatorun klik anına GÖRƏ hesablanmır.
        // İşçi 13:00-da PIN vurub qayıtdı; operator 13:20-də təsdiqlədi → cərimə 13:00-a görə.
        var req = LeaveRequest.Open(Guid.NewGuid(), Tenant, Emp, Store, T0, employeeIsInStore: true);
        var claimed = T0.AddMinutes(60);   // 60 dəq sonra qayıtdı
        var verified = T0.AddMinutes(80);  // 80 dəq sonra operator klik etdi

        req.ClaimReturn(claimed);
        var penalty = req.VerifyReturn(Op, verified);

        Assert.Equal(60, penalty.ElapsedMinutes);   // 13:00 - 12:00 (nümunə), operator vaxtı deyil
        Assert.Equal(claimed, req.ActualReturnTime);
    }

    [Fact]
    public void VerifyReturn_ExplicitActualReturnTime_Overrides_Chain()
    {
        var req = LeaveRequest.Open(Guid.NewGuid(), Tenant, Emp, Store, T0, employeeIsInStore: true);
        req.ClaimReturn(T0.AddMinutes(60));

        // Delta HƏDD-ALTI saxlanılır (80 → 70, yəni 20 dəq < 30 dual-control həddi).
        // Əvvəl bu test 30 dəqiqəlik delta işlədirdi və beləliklə dual-control
        // BYPASS-ını sabitləşdirirdi: hadisəyə `RequiresDualControl: true` yazılırdı,
        // amma heç nə bloklamırdı. Test etdiyi əsl davranış — «açıq vaxt zənciri əvəz
        // edir» — dəyişmir, yalnız hədd-üstü hal ayrıca testə çıxarıldı
        // (`VerifyReturn_ExplicitTime_AboveDualControlThreshold_Blocked`).
        var explicitActual = T0.AddMinutes(50);
        req.VerifyReturn(Op, T0.AddMinutes(70), actualReturnTime: explicitActual);
        Assert.Equal(explicitActual, req.ActualReturnTime);
    }

    [Fact]
    public void VerifyReturn_ExplicitTime_AboveDualControlThreshold_Blocked()
    {
        // CLAUDE.md §5 — dual-control eskalasiyası. 30+ dəqiqəlik vaxt düzəlişi
        // təsdiq ekranından KEÇMƏMƏLİDİR: düzgün yol (`ApplyManualOverride`) həmin
        // deltada `IsEffective=false` qoyur və vaxt ikinci təsdiqə qədər qüvvəyə minmir.
        var req = LeaveRequest.Open(Guid.NewGuid(), Tenant, Emp, Store, T0, employeeIsInStore: true);
        req.ClaimReturn(T0.AddMinutes(60));

        var ex = Assert.Throws<InvalidOperationException>(() =>
            req.VerifyReturn(Op, T0.AddMinutes(80), actualReturnTime: T0.AddMinutes(50)));

        Assert.Contains("cüt nəzarət", ex.Message);
        // Fail-closed: heç bir mutasiya baş verməyib.
        Assert.Equal(LeaveStatus.PendingReturnVerification, req.Status);
        Assert.Null(req.VerifiedAt);
    }

    [Fact]
    public void VerifyReturn_Only_From_Pending_Or_Escalated()
    {
        var req = LeaveRequest.Open(Guid.NewGuid(), Tenant, Emp, Store, T0, employeeIsInStore: true);
        Assert.Throws<InvalidOperationException>(() => req.VerifyReturn(Op, T0.AddMinutes(30)));
    }

    // ─────────────────────────── MANUAL OVERRIDE (4 VALİDASİYA) ─────────────────────────── //

    [Fact]
    public void ManualOverride_Rejects_Time_Before_Requested()
    {
        var req = Pending();
        Assert.Throws<InvalidOperationException>(() => req.ApplyManualOverride(
            Op, T0.AddMinutes(-1), T0.AddMinutes(30), "səbəb ən azı on simvol"));
    }

    [Fact]
    public void ManualOverride_Rejects_Future_Time()
    {
        var req = Pending();
        Assert.Throws<InvalidOperationException>(() => req.ApplyManualOverride(
            Op, T0.AddMinutes(60), T0.AddMinutes(30), "səbəb ən azı on simvol"));
    }

    [Fact]
    public void ManualOverride_Rejects_Short_Reason()
    {
        var req = Pending();
        Assert.Throws<InvalidOperationException>(() => req.ApplyManualOverride(
            Op, T0.AddMinutes(20), T0.AddMinutes(30), "qısa"));
    }

    [Fact]
    public void ManualOverride_Under_30min_Does_Not_Require_DualControl()
    {
        var req = Pending();
        var over = req.ApplyManualOverride(Op, T0.AddMinutes(20), T0.AddMinutes(30), "səbəb ən azı on simvol");
        Assert.False(over.RequiresDualControl);
        Assert.True(over.IsEffective);   // dual-control yoxdur → dərhal effektiv
    }

    [Fact]
    public void ManualOverride_30plus_min_Requires_DualControl_And_Not_Effective_Until_Approved()
    {
        var req = Pending();
        // System 13:00, overridden 12:30 → delta 30 dəq → dual-control.
        var over = req.ApplyManualOverride(Op, T0, T0.AddMinutes(30), "səbəb ən azı on simvol");
        Assert.True(over.RequiresDualControl);
        Assert.False(over.IsEffective);   // fail-closed: təsdiq gözləyir
        Assert.True(over.IsPendingApproval);
    }

    // ─────────────────────────── DUAL-CONTROL M-5 (3 SONLUQ) ─────────────────────────── //

    [Fact]
    public void ApproveOverride_By_Self_Is_Blocked()
    {
        // Vəzifə ayrılığı: operator öz override-ını təsdiqləyə bilməz.
        var req = Pending();
        req.ApplyManualOverride(Op, T0, T0.AddMinutes(30), "səbəb ən azı on simvol");
        Assert.Throws<InvalidOperationException>(() => req.ApproveOverride(Op, T0.AddMinutes(31)));
    }

    [Fact]
    public void ApproveOverride_After_Verified_Is_Blocked_M5()
    {
        // Cərimə artıq verify_return anında yazılıb — geriyə dönük düzəliş qadağandır.
        var req = Pending();
        req.ApplyManualOverride(Op, T0, T0.AddMinutes(30), "səbəb ən azı on simvol");
        // dual-control qeydsiz — override effektivdir amma req hələ 🟡; verify edim
        // amma yoxlamaq üçün: dual-control YOX ola bilər, bu case-də IsEffective true.
        // Verified statusa keçək başqa override ilə (30-dan az delta yoxdur).
        var reqB = Pending();
        reqB.ApplyManualOverride(Op, T0.AddMinutes(5), T0.AddMinutes(10), "kiçik düzəliş uzunluq");
        reqB.VerifyReturn(Op2, T0.AddMinutes(15));
        // Verify edildikdən sonra ApproveOverride → M-5 qadağası.
        Assert.Throws<InvalidOperationException>(() => reqB.ApproveOverride(Op2, T0.AddMinutes(20)));
    }

    [Fact]
    public void ExpireOverride_Rejects_As_Timeout_With_Null_RejectedBy()
    {
        var req = Pending();
        var over = req.ApplyManualOverride(Op, T0, T0.AddMinutes(30), "səbəb ən azı on simvol");

        // 60 dəq keçdi, timeout hədd 45.
        Assert.True(req.ExpireOverride(T0.AddMinutes(90), timeoutMinutes: 45));
        Assert.True(over.IsRejected);
        Assert.Null(over.RejectedBy);   // insan qərar vermədi
        Assert.False(over.IsEffective);
    }

    [Fact]
    public void RejectOverride_By_Approver_Sets_RejectedBy()
    {
        var req = Pending();
        var over = req.ApplyManualOverride(Op, T0, T0.AddMinutes(30), "səbəb ən azı on simvol");
        req.RejectOverride(Op2, T0.AddMinutes(31), "təsdiqçi rədd etdi burada");
        Assert.True(over.IsRejected);
        Assert.Equal(Op2, over.RejectedBy);
    }

    // ─────────────────────────── 45-DƏQ TIMEOUT ESKALASİYASI ─────────────────────────── //

    [Fact]
    public void EscalateTimeout_Requires_Full_Wait_Window()
    {
        // Pending() ReturnClaimedTime-i T0+30-a təyin edir; waiting = now - claimed.
        var req = Pending();
        Assert.False(req.EscalateTimeout(T0.AddMinutes(30 + 44), timeoutMinutes: 45));
        Assert.True(req.EscalateTimeout(T0.AddMinutes(30 + 45), timeoutMinutes: 45));
        Assert.Equal(LeaveStatus.TimeoutEscalated, req.Status);
    }

    [Fact]
    public void AssertCanResolveTimeout_Blocks_StoreManager()
    {
        // Dual-control tiering — Store Manager QƏSDƏN istisna.
        Assert.Throws<UnauthorizedAccessException>(() =>
            LeaveRequest.AssertCanResolveTimeout(SystemRole.StoreManager));
        LeaveRequest.AssertCanResolveTimeout(SystemRole.HrAdmin);
        LeaveRequest.AssertCanResolveTimeout(SystemRole.Ceo);
        LeaveRequest.AssertCanResolveTimeout(SystemRole.Root);
    }

    // ─────────────────────────── LEAVEPENALTY ─────────────────────────── //

    [Fact]
    public void Penalty_Formula_Total_Equals_Allowance_Plus_2x_Delay()
    {
        // 60 dəq icazə, 90 dəq sonra qayıdış → delay=30, total=120.
        var p = LeavePenalty.Calculate(T0, T0.AddMinutes(90), allowanceMinutes: 60);
        Assert.Equal(90, p.ElapsedMinutes);
        Assert.Equal(30, p.DelayMinutes);
        Assert.Equal(120, p.TotalMinutes);
        Assert.True(p.IsLate);
    }

    [Fact]
    public void Penalty_Under_Allowance_Has_Zero_Delay()
    {
        var p = LeavePenalty.Calculate(T0, T0.AddMinutes(45), allowanceMinutes: 60);
        Assert.Equal(0, p.DelayMinutes);
        Assert.Equal(60, p.TotalMinutes);
        Assert.False(p.IsLate);
    }

    [Fact]
    public void Penalty_Rejects_Return_Before_Requested()
    {
        Assert.Throws<ArgumentException>(() =>
            LeavePenalty.Calculate(T0, T0.AddMinutes(-1), allowanceMinutes: 0));
    }

    // ─────────────────────────── köməkçi ─────────────────────────── //

    private static LeaveRequest Pending()
    {
        var r = LeaveRequest.Open(Guid.NewGuid(), Tenant, Emp, Store, T0, employeeIsInStore: true);
        r.ClaimReturn(T0.AddMinutes(30));
        r.CollectEvents();
        return r;
    }
}
