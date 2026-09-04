using System;
using KompasOS.Core.Domain.Leaves;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// K-16 — CÜT NƏZARƏTİN «ƏBƏDİ GÖZLƏMƏ» QÜSURU.
///
/// <para>
/// <b>Qüsurun zənciri:</b> operator 30 dəqiqədən böyük vaxt düzəlişi tətbiq edir →
/// <see cref="ManualOverride.IsPendingApproval"/> <c>true</c> (fail-closed, DÜZGÜN) →
/// sətir DB-yə yazılır. LAKİN <c>LeaveRequest.Reconstitute</c> <c>Override</c>-ı
/// <b>həmişə <c>null</c></b> qoyurdu və <c>manual_time_overrides</c> cədvəlinə heç nə
/// yazılmırdı. Nəticədə sətir yenidən oxunan kimi düzəliş İTİRDİ:
/// <list type="number">
/// <item>ikinci təsdiq FİZİKİ OLARAQ mümkün deyildi — təsdiqləyəcək obyekt yox idi;</item>
/// <item>operator ikinci cəhd də edə bilmirdi, çünki <c>RequireNoPendingOverride</c>
/// yalnız YADDAŞDA işləyirdi və proses yenidən başlayanda vəziyyət «təmiz» görünürdü —
/// yəni qadağa ilə icazə arasında sükutlu uyğunsuzluq vardı.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Yükdaşıyan test — <see cref="A_pending_override_survives_a_reload_so_the_second_approval_is_possible"/>:</b>
/// <c>LeaveRequest.Reconstitute</c>-dəki <c>Override = manualOverride</c> mənimsətməsi
/// silinsə (yəni köhnə davranışa qayıdılsa) test dərhal sınır.
/// </para>
/// </summary>
public class ManualOverrideRehydrationTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Operator = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Approver = new("55555555-5555-5555-5555-555555555555");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Sətir DB-dən yenidən oxunduqdan SONRA da gözləyən düzəliş görünür və ikinci şəxs
    /// onu təsdiqləyə bilir. Bu, K-16-nın həll etdiyi əsas hal.
    /// </summary>
    [Fact]
    public void A_pending_override_survives_a_reload_so_the_second_approval_is_possible()
    {
        var reloaded = ReloadWithPendingOverride();

        Assert.NotNull(reloaded.Override);
        Assert.True(reloaded.Override!.IsPendingApproval);
        Assert.False(reloaded.Override.IsEffective);

        // İkinci təsdiq — məhz bu, əvvəl mümkün DEYİLDİ.
        reloaded.ApproveOverride(Approver, T0.AddMinutes(50));

        Assert.True(reloaded.Override.IsEffective);
        Assert.Equal(Approver, reloaded.Override.ApprovedBy);
    }

    /// <summary>
    /// Təsdiqdən ƏVVƏL düzəliş cərimə bazasına TƏSİR ETMİR (M-5 fail-closed), təsdiqdən
    /// SONRA isə qüvvəyə minir. Əks halda «gözləyən» düzəliş sükutla pul kəsintisini azaldardı.
    /// </summary>
    [Fact]
    public void A_pending_override_does_not_move_the_fine_basis_until_it_is_approved()
    {
        var reloaded = ReloadWithPendingOverride();
        var claimed = T0.AddMinutes(45);

        Assert.Equal(claimed, reloaded.ResolvedReturnTime(T0.AddMinutes(60)));

        reloaded.ApproveOverride(Approver, T0.AddMinutes(50));

        Assert.Equal(T0.AddMinutes(5), reloaded.ResolvedReturnTime(T0.AddMinutes(60)));
    }

    /// <summary>
    /// Vaxt düzəlişi bərpa OLUNMAYANDA (köhnə davranış) ikinci təsdiq mümkün deyil.
    /// Bu test qüsurun NƏ OLDUĞUNU sənədləşdirir və düzəlişin lazımlığını sabitləşdirir.
    /// </summary>
    [Fact]
    public void Without_rehydration_the_second_approval_has_nothing_to_approve()
    {
        var withoutOverride = LeaveRequest.Reconstitute(
            id: Guid.NewGuid(), tenantId: Tenant, employeeId: Emp, storeId: Store,
            requestedTime: T0, leaveTypeId: null, allowanceMinutes: 30, ntpVerified: true,
            status: LeaveStatus.PendingReturnVerification,
            returnClaimedTime: T0.AddMinutes(45),
            actualReturnTime: null, verifiedAt: null, verifiedBy: null,
            escalatedAt: null, penalty: null);

        Assert.Null(withoutOverride.Override);
        Assert.Throws<InvalidOperationException>(
            () => withoutOverride.ApproveOverride(Approver, T0.AddMinutes(50)));
    }

    /// <summary>
    /// Rədd edilmiş düzəliş bərpadan sonra da RƏDD qalır — «təsdiq gözləyir» kimi
    /// oxunsaydı, bir dəfə rədd edilmiş vaxt ikinci dəfə təsdiqlənə bilərdi.
    /// </summary>
    [Fact]
    public void A_rejected_override_stays_rejected_after_a_reload()
    {
        var rejected = ManualOverride.Reconstitute(
            operatorId: Operator, systemTime: T0.AddMinutes(45), overriddenTime: T0.AddMinutes(5),
            reason: "Kamera qeydi yoxlanıldı, saat fərqi var idi.", deltaMinutes: 40,
            requiresDualControl: true,
            approvedBy: null, approvedAt: null,
            rejectedBy: Approver, rejectedAt: T0.AddMinutes(50),
            rejectionReason: "Kamera qeydi bunu təsdiqləmir.");

        Assert.True(rejected.IsRejected);
        Assert.False(rejected.IsPendingApproval);
        Assert.False(rejected.IsEffective);
        Assert.Throws<InvalidOperationException>(() => rejected.Approve(Approver, T0.AddHours(1)));
    }

    /// <summary>
    /// Həddin ALTINDAKI düzəliş (<c>AUTO_APPROVED</c>) ikinci təsdiq TƏLƏB ETMİR və
    /// bərpadan sonra dərhal qüvvədədir — cüt nəzarət növbəsini lazımsız sətirlərlə
    /// doldurmaq operatoru həqiqi sətirlərdən yayındırardı.
    /// </summary>
    [Fact]
    public void An_auto_approved_override_is_effective_immediately_after_a_reload()
    {
        var auto = ManualOverride.Reconstitute(
            operatorId: Operator, systemTime: T0.AddMinutes(20), overriddenTime: T0.AddMinutes(10),
            reason: "Kiçik saat fərqi düzəldildi.", deltaMinutes: 10,
            requiresDualControl: false,
            approvedBy: null, approvedAt: null,
            rejectedBy: null, rejectedAt: null, rejectionReason: null);

        Assert.False(auto.IsPendingApproval);
        Assert.True(auto.IsEffective);
    }

    /// <summary>DB-dən oxunmuş sətrin ekvivalenti: 40 dəqiqəlik (hədddən böyük) gözləyən düzəliş.</summary>
    private static LeaveRequest ReloadWithPendingOverride()
    {
        var pending = ManualOverride.Reconstitute(
            operatorId: Operator,
            systemTime: T0.AddMinutes(45),
            overriddenTime: T0.AddMinutes(5),
            reason: "Kamera qeydi yoxlanıldı, saat fərqi var idi.",
            deltaMinutes: 40,
            requiresDualControl: true,
            approvedBy: null, approvedAt: null,
            rejectedBy: null, rejectedAt: null, rejectionReason: null);

        return LeaveRequest.Reconstitute(
            id: Guid.NewGuid(), tenantId: Tenant, employeeId: Emp, storeId: Store,
            requestedTime: T0, leaveTypeId: null, allowanceMinutes: 30, ntpVerified: true,
            status: LeaveStatus.PendingReturnVerification,
            returnClaimedTime: T0.AddMinutes(45),
            actualReturnTime: null, verifiedAt: null, verifiedBy: null,
            escalatedAt: null, penalty: null,
            manualOverride: pending);
    }
}
