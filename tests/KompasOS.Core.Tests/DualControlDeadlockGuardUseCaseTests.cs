using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC bölmə 3 / Faza 2.4 — Dual-Control Deadlock Guard
/// (<see cref="DualControlDeadlockGuardUseCase"/>, Python <c>dual_control_guard.py</c>).
/// <b>Kritik invariantlar:</b>
/// (1) guard BLOKLAMIR, XƏBƏRDARLIQ verir — heç bir yol istisna atmır;
/// (2) xəbərdarlıq SÜKUTLA keçmir — audit + <c>security_events</c> HƏR flag üçün AYRICA yazılır;
/// (3) bildiriş ƏN ÇOX İKİ sətirdir (dual-control ayrıca + qalanların toplusu);
/// (4) <c>ApproverCount</c> heç vaxt mənfi olmur;
/// (5) örtük SIRASI <see cref="DeadlockCriticalFlags.Ordered"/> ilə eynidir.
/// </summary>
public class DualControlDeadlockGuardUseCaseTests
{
    private static readonly TenantScope Tenant =
        TenantScope.Create(new Guid("11111111-1111-1111-1111-111111111111"));

    private const string DualFlag = DeadlockCriticalFlags.DualControlApprovalFlag;
    private const string NonDualFlag = "can_verify_returns";

    // ─────────────────────────── SAĞLAM HAL ─────────────────────────── //

    [Fact]
    public async Task Check_All_Flags_Covered_Is_Healthy_And_Silent()
    {
        var (uc, _, notifier, events) = Make(all: 2);

        var result = await uc.CheckAsync(Tenant);

        Assert.True(result.IsHealthy);
        Assert.False(result.IsDeadlocked);
        Assert.Equal(2, result.ApproverCount);
        Assert.Null(result.WarningAz);
        Assert.Empty(result.MissingFlags);
        Assert.Empty(notifier.Sent);
        Assert.Empty(events.Events);
    }

    [Fact]
    public async Task Check_Coverage_Order_Matches_Catalog_Order()
    {
        // SIRA SABİTDİR — audit və ekran sətirləri hər icrada eyni ardıcıllıqdadır.
        var (uc, _, _, _) = Make(all: 1);

        var result = await uc.CheckAsync(Tenant);

        Assert.Equal(
            DeadlockCriticalFlags.Ordered.Select(f => f.FlagCode).ToList(),
            result.Coverages.Select(c => c.FlagCode).ToList());
    }

    // ─────────────────────────── DUAL-CONTROL BOŞLUĞU ─────────────────────────── //

    [Fact]
    public async Task Check_No_DualControl_Holder_Is_Deadlocked_With_Literal_Warning()
    {
        var (uc, counter, notifier, events) = Make(all: 1);
        counter.Set(DualFlag, 0);

        var result = await uc.CheckAsync(Tenant);

        Assert.False(result.IsHealthy);
        Assert.True(result.IsDeadlocked);
        Assert.Equal(0, result.ApproverCount);
        // Mətn HƏRFƏN qorunur — ekran və bildiriş auditoriyası ona bağlıdır.
        Assert.Equal(DualControlDeadlockGuardUseCase.WarningBodyAz, result.WarningAz);
        Assert.Equal(new[] { DualFlag }, result.MissingFlags);

        var sent = Assert.Single(notifier.Sent);
        Assert.Equal(DualControlDeadlockGuardUseCase.EventDualControlDeadlockRisk, sent.Category);
        Assert.Equal(DualControlDeadlockGuardUseCase.WarningTitleAz, sent.TitleAz);
        Assert.Equal(DualControlDeadlockGuardUseCase.WarningBodyAz, sent.BodyAz);
        Assert.True(sent.IsCritical);
        Assert.Null(sent.RecipientId); // icazə paylaya bilən rollar (auditoriya cədvəli)

        var evt = Assert.Single(events.Events);
        Assert.Equal(DualControlDeadlockGuardUseCase.EventDualControlDeadlockRisk, evt.EventType);
        Assert.Equal(DualFlag, evt.Details["flag"]);
    }

    [Fact]
    public async Task Check_Only_NonDual_Flag_Missing_Stays_Healthy_But_Warns()
    {
        // `ApproverCount`/`IsHealthy` YALNIZ dual-control flagına aiddir — mənası dəyişməyib.
        var (uc, counter, notifier, events) = Make(all: 1);
        counter.Set(NonDualFlag, 0);

        var result = await uc.CheckAsync(Tenant);

        Assert.True(result.IsHealthy);
        Assert.Equal(1, result.ApproverCount);
        Assert.Equal(new[] { NonDualFlag }, result.MissingFlags);

        // Dual-control sətri GÖNDƏRİLMİR — yalnız toplu sətir.
        var sent = Assert.Single(notifier.Sent);
        Assert.Equal(DualControlDeadlockGuardUseCase.EventPermissionCoverageGap, sent.Category);
        Assert.Contains(NonDualFlag, sent.BodyAz);

        var evt = Assert.Single(events.Events);
        Assert.Equal(DualControlDeadlockGuardUseCase.EventPermissionCoverageGap, evt.EventType);
    }

    [Fact]
    public async Task Check_Fresh_Tenant_Sends_At_Most_Two_Notifications()
    {
        // Yeni kirayəçidə BÜTÜN flaglar boşdur — hər biri üçün ayrıca bildiriş paneli
        // səs-küydə boğardı. Bildiriş TOPLANIR, sübut (audit + security_events) isə AYRICA.
        var (uc, _, notifier, events) = Make(all: 0);

        var result = await uc.CheckAsync(Tenant);

        Assert.False(result.IsHealthy);
        Assert.Equal(DeadlockCriticalFlags.Ordered.Count, result.MissingFlags.Count);
        Assert.Equal(2, notifier.Sent.Count);
        Assert.Equal(
            new[]
            {
                DualControlDeadlockGuardUseCase.EventDualControlDeadlockRisk,
                DualControlDeadlockGuardUseCase.EventPermissionCoverageGap,
            },
            notifier.Sent.Select(n => n.Category).ToList());
        // Sübut isə HƏR flag üçün ayrıca — «hansı flag nə vaxt boşaldı?» cavabsız qalmasın.
        Assert.Equal(DeadlockCriticalFlags.Ordered.Count, events.Events.Count);
    }

    [Fact]
    public async Task Check_Never_Throws_And_Works_Without_Optional_Ports()
    {
        // DAVRANIŞ QƏRARI: guard BLOKLAMIR. Bildiriş/security kanalı bağlı olmasa da yoxlama işləyir.
        var counter = new FakeCounter();
        var uc = new DualControlDeadlockGuardUseCase(counter, new NoopAudit());

        var result = await uc.CheckAsync(Tenant);

        Assert.True(result.IsDeadlocked);
        Assert.Equal(0, result.ApproverCount);
    }

    // ─────────────────────────── CheckBeforeFlagLoss (AF-1/AF-8) ─────────────────────────── //

    [Fact]
    public async Task BeforeFlagLoss_Last_DualControl_Holder_Warns_With_Dual_Text()
    {
        var (uc, counter, _, events) = Make(all: 3);
        counter.Set(DualFlag, 1);

        var result = await uc.CheckBeforeFlagLossAsync(Tenant, new[] { DualFlag });

        Assert.False(result.IsHealthy);
        Assert.Equal(0, result.ApproverCount);
        Assert.Equal(DualControlDeadlockGuardUseCase.WarningBodyAz, result.WarningAz);
        Assert.Equal(new[] { DualFlag }, result.MissingFlags);
        // Dəyişiklikdən SONRAKI şəkil: yalnız itirilən flag sıfırlanır, digərləri toxunulmur.
        Assert.Equal(3, result.Coverages.Single(c => c.FlagCode == NonDualFlag).HolderCount);

        var evt = Assert.Single(events.Events);
        Assert.Equal(DualControlDeadlockGuardUseCase.EventDualControlLastApproverRemoved, evt.EventType);
        Assert.Equal(0, evt.Details["remaining_after_change"]);
    }

    [Fact]
    public async Task BeforeFlagLoss_Last_NonDual_Holder_Uses_That_Flags_Warning()
    {
        // AF-8: custom rol da düzgün sayılır — sual ROL deyil, FLAG üzərindən verilir.
        var (uc, counter, _, events) = Make(all: 2);
        counter.Set(NonDualFlag, 1);

        var result = await uc.CheckBeforeFlagLossAsync(Tenant, new[] { NonDualFlag });

        Assert.False(result.IsHealthy);
        Assert.Equal(2, result.ApproverCount); // dual-control TOXUNULMAYIB
        var expected = new FlagCoverage(
            NonDualFlag, 0, DeadlockCriticalFlags.ByFlagCode[NonDualFlag].ImpactAz).WarningAz();
        Assert.Equal(expected, result.WarningAz);
        Assert.Equal(new[] { NonDualFlag }, result.MissingFlags);

        var evt = Assert.Single(events.Events);
        Assert.Equal(DualControlDeadlockGuardUseCase.EventPermissionLastHolderRemoved, evt.EventType);
    }

    [Fact]
    public async Task BeforeFlagLoss_More_Than_One_Holder_Leaves_Result_Untouched()
    {
        var (uc, _, _, events) = Make(all: 2);

        var result = await uc.CheckBeforeFlagLossAsync(Tenant, new[] { DualFlag, NonDualFlag });

        Assert.True(result.IsHealthy);
        Assert.Equal(2, result.ApproverCount);
        Assert.Empty(result.MissingFlags);
        Assert.Empty(events.Events); // son daşıyıcı itirilmir → hadisə yoxdur
    }

    [Fact]
    public async Task BeforeFlagLoss_Ignores_NonCritical_Flags()
    {
        // `can_manage_employees` kritik siyahıda DEYİL: itirilməsi əməliyyatı çətinləşdirir,
        // lakin GÖZLƏYƏN sətir yaratmır.
        var (uc, _, _, events) = Make(all: 1);

        var result = await uc.CheckBeforeFlagLossAsync(Tenant, new[] { "can_manage_employees" });

        Assert.True(result.IsHealthy);
        Assert.Empty(events.Events);
    }

    [Fact]
    public async Task BeforeFlagLoss_Empty_List_Returns_Plain_Check()
    {
        var (uc, counter, _, _) = Make(all: 1);
        counter.Set(DualFlag, 0);

        var result = await uc.CheckBeforeFlagLossAsync(Tenant, Array.Empty<string>());

        Assert.False(result.IsHealthy);
        Assert.Equal(DualControlDeadlockGuardUseCase.WarningBodyAz, result.WarningAz);
    }

    // ─────────────────────────── CheckBeforeChange (bölmə 3) ─────────────────────────── //

    [Fact]
    public async Task BeforeChange_Removing_Last_Approver_Warns_And_Counts_Zero()
    {
        var (uc, counter, _, events) = Make(all: 1);
        counter.Set(DualFlag, 1);

        var result = await uc.CheckBeforeChangeAsync(Tenant, removingApprover: true);

        Assert.False(result.IsHealthy);
        Assert.Equal(0, result.ApproverCount);
        Assert.Equal(DualControlDeadlockGuardUseCase.WarningBodyAz, result.WarningAz);
        // Coverages QƏSDƏN boşdur — «genişləndirilmiş yoxlama aparılmayıb», «sağlamdır» DEYİL.
        Assert.Empty(result.Coverages);

        Assert.Contains(
            events.Events,
            e => e.EventType == DualControlDeadlockGuardUseCase.EventDualControlLastApproverRemoved
                 && Equals(e.Details["remaining_after_change"], 0));
    }

    [Fact]
    public async Task BeforeChange_ApproverCount_Never_Goes_Negative()
    {
        var (uc, counter, _, events) = Make(all: 1);
        counter.Set(DualFlag, 0);

        var result = await uc.CheckBeforeChangeAsync(Tenant, removingApprover: true);

        Assert.Equal(0, result.ApproverCount);
        Assert.False(result.IsHealthy);
        Assert.All(
            events.Events.Where(e =>
                e.EventType == DualControlDeadlockGuardUseCase.EventDualControlLastApproverRemoved),
            e => Assert.Equal(0, e.Details["remaining_after_change"]));
    }

    [Fact]
    public async Task BeforeChange_With_Spare_Approvers_Stays_Healthy()
    {
        var (uc, counter, _, events) = Make(all: 1);
        counter.Set(DualFlag, 3);

        var result = await uc.CheckBeforeChangeAsync(Tenant, removingApprover: true);

        Assert.True(result.IsHealthy);
        Assert.Equal(3, result.ApproverCount);
        Assert.Empty(events.Events);
    }

    [Fact]
    public async Task BeforeChange_Not_Removing_Approver_Is_Passthrough()
    {
        var (uc, counter, _, _) = Make(all: 1);
        counter.Set(DualFlag, 1);

        var result = await uc.CheckBeforeChangeAsync(Tenant, removingApprover: false);

        Assert.True(result.IsHealthy);
        Assert.Equal(1, result.ApproverCount);
        Assert.NotEmpty(result.Coverages);
    }

    // ─────────────────────────── FlagCoverage ─────────────────────────── //

    [Fact]
    public void FlagCoverage_Health_And_Warning_Text()
    {
        Assert.True(new FlagCoverage("x", 1, "təsir").IsHealthy);
        Assert.False(new FlagCoverage("x", 0, "təsir").IsHealthy);
        Assert.Equal(
            "Hazırda «x» səlahiyyətinə malik aktiv istifadəçi yoxdur — təsir. " +
            "Ən azı bir hesaba bu səlahiyyəti verin.",
            new FlagCoverage("x", 0, "təsir").WarningAz());
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static (DualControlDeadlockGuardUseCase Uc, FakeCounter Counter,
        FakeNotifier Notifier, FakeSecurityEvents Events) Make(int all)
    {
        var counter = new FakeCounter();
        foreach (var flag in DeadlockCriticalFlags.Ordered)
            counter.Set(flag.FlagCode, all);
        var notifier = new FakeNotifier();
        var events = new FakeSecurityEvents();
        var uc = new DualControlDeadlockGuardUseCase(counter, new NoopAudit(), notifier, events);
        return (uc, counter, notifier, events);
    }

    private sealed class FakeCounter : IFlagHolderCounter
    {
        private readonly ConcurrentDictionary<string, int> _counts = new(StringComparer.Ordinal);

        public void Set(string flagCode, int count) => _counts[flagCode] = count;

        public Task<int> CountActiveWithFlagAsync(
            TenantScope tenantScope, string flagCode, CancellationToken ct = default) =>
            Task.FromResult(_counts.TryGetValue(flagCode, out var v) ? v : 0);
    }

    private sealed record SentNotification(
        Guid? RecipientId, string Category, string TitleAz, string BodyAz, bool IsCritical);

    private sealed class FakeNotifier : IDeadlockGuardNotifier
    {
        private readonly List<SentNotification> _sent = new();

        public IReadOnlyList<SentNotification> Sent => _sent;

        public Task NotifyAsync(
            TenantScope tenantScope, Guid? recipientId, string category,
            string titleAz, string bodyAz, bool isCritical, CancellationToken ct = default)
        {
            _sent.Add(new SentNotification(recipientId, category, titleAz, bodyAz, isCritical));
            return Task.CompletedTask;
        }
    }

    private sealed record SecurityEventRow(string EventType, IReadOnlyDictionary<string, object?> Details);

    private sealed class FakeSecurityEvents : ISecurityEventRecorder
    {
        private readonly List<SecurityEventRow> _events = new();

        public IReadOnlyList<SecurityEventRow> Events => _events;

        public Task RecordAsync(
            TenantScope tenantScope, string eventType,
            IReadOnlyDictionary<string, object?> details, CancellationToken ct = default)
        {
            _events.Add(new SecurityEventRow(eventType, details));
            return Task.CompletedTask;
        }
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
