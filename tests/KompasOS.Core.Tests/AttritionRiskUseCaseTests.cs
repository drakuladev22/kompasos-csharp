using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Analytics;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

public class AttritionRiskUseCaseTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 4, 15, 3, 0, 0, TimeSpan.Zero);
    private static readonly AttritionWeights Weights = new(
        FineTrendWeight: 10,
        AttendanceViolationWeight: 15,
        NewHireRiskPoints: 20,
        NewHireThresholdMonths: 6,
        LeaveUsageWeight: 25,
        WindowMonths: 3,
        HighRiskThreshold: 60);

    [Fact]
    public void Calculator_Adds_Fine_Trend_And_Absences()
    {
        var signals = new EmployeeAttritionSignals(
            EmployeeId: Guid.NewGuid(), StoreId: null, HireDate: new DateOnly(2020, 1, 1),
            FineCountRecentHalf: 5, FineCountPriorHalf: 1,
            UnauthorizedAbsences: 2, LeaveMinutesUsed: 0);

        var result = AttritionRiskCalculator.Calculate(signals, Weights, monthlyLeaveMinutesLimit: 600,
            asOf: new DateOnly(2026, 4, 15));

        // 4 trend × 10 + 2 absence × 15 = 70
        Assert.Equal(70d, result.Score);
        Assert.True(result.IsHighRisk);
    }

    [Fact]
    public void Calculator_Caps_At_100()
    {
        var signals = new EmployeeAttritionSignals(
            EmployeeId: Guid.NewGuid(), StoreId: null, HireDate: null,
            FineCountRecentHalf: 30, FineCountPriorHalf: 0,   // 30 × 10 = 300
            UnauthorizedAbsences: 0, LeaveMinutesUsed: 0);

        var result = AttritionRiskCalculator.Calculate(signals, Weights, 600, new DateOnly(2026, 4, 15));

        Assert.Equal(100d, result.Score);
        Assert.Contains(result.Factors, f => f.Signal == AttritionSignal.ScoreCap);
    }

    [Fact]
    public void Calculator_NewHire_Bonus_Only_Under_Threshold()
    {
        var recent = new EmployeeAttritionSignals(
            Guid.NewGuid(), null, HireDate: new DateOnly(2026, 3, 1),  // 1.5 ay
            0, 0, 0, 0);
        var veteran = new EmployeeAttritionSignals(
            Guid.NewGuid(), null, HireDate: new DateOnly(2020, 1, 1),
            0, 0, 0, 0);
        var asOf = new DateOnly(2026, 4, 15);

        Assert.Contains(AttritionRiskCalculator.Calculate(recent, Weights, 600, asOf).Factors,
            f => f.Signal == AttritionSignal.NewHire);
        Assert.DoesNotContain(AttritionRiskCalculator.Calculate(veteran, Weights, 600, asOf).Factors,
            f => f.Signal == AttritionSignal.NewHire);
    }

    [Fact]
    public async Task Notification_Order_Store_Manager_Then_HrAdmin()
    {
        var emp = Guid.NewGuid();
        var store = Guid.NewGuid();
        var provider = new StaticSignals(new[]
        {
            new EmployeeAttritionSignals(emp, store, new DateOnly(2020, 1, 1),
                FineCountRecentHalf: 8, FineCountPriorHalf: 0,
                UnauthorizedAbsences: 0, LeaveMinutesUsed: 0),   // 80 → high risk
        });
        var notifier = new RecordingNotifier();
        var uc = MakeUc(provider, notifier);

        await uc.RecalculateAllAsync(Tenant);

        Assert.Equal(2, notifier.Calls.Count);
        Assert.Equal("store", notifier.Calls[0]);
        Assert.Equal("hr", notifier.Calls[1]);
    }

    [Fact]
    public async Task Repeat_High_Risk_Silences_Duplicate_Notification()
    {
        var emp = Guid.NewGuid();
        var store = Guid.NewGuid();
        var provider = new StaticSignals(new[]
        {
            new EmployeeAttritionSignals(emp, store, new DateOnly(2020, 1, 1),
                8, 0, 0, 0),   // 80
        });
        var repo = new FakeRepo();
        // dünənki bal 75 (hədddən yuxarı) idi — bildiriş getməməlidir.
        repo.Preload(new AttritionRiskScore(Tenant, emp, 75d, new DateOnly(2026, 4, 14), Now, Array.Empty<AttritionFactor>()));
        var notifier = new RecordingNotifier();
        var uc = MakeUc(provider, notifier, repo);

        var report = await uc.RecalculateAllAsync(Tenant);

        Assert.Equal(1, report.HighRiskCount);
        Assert.Equal(0, report.NotificationsSent);
        Assert.Empty(notifier.Calls);
    }

    [Fact]
    public async Task Rising_From_Low_To_High_Fires_Notification()
    {
        var emp = Guid.NewGuid();
        var store = Guid.NewGuid();
        var provider = new StaticSignals(new[]
        {
            new EmployeeAttritionSignals(emp, store, new DateOnly(2020, 1, 1),
                8, 0, 0, 0),
        });
        var repo = new FakeRepo();
        // dünənki bal 40 (hədddən aşağı) — bu gün 80-ə qalxır.
        repo.Preload(new AttritionRiskScore(Tenant, emp, 40d, new DateOnly(2026, 4, 14), Now, Array.Empty<AttritionFactor>()));
        var notifier = new RecordingNotifier();
        var uc = MakeUc(provider, notifier, repo);

        var report = await uc.RecalculateAllAsync(Tenant);

        Assert.Equal(1, report.NotificationsSent);
    }

    [Fact]
    public async Task Aggregate_Audit_Row_Written_With_Counts()
    {
        var provider = new StaticSignals(Array.Empty<EmployeeAttritionSignals>());
        var audit = new CapturingAudit();
        var uc = MakeUc(provider, new RecordingNotifier(), audit: audit);

        await uc.RecalculateAllAsync(Tenant);

        Assert.Single(audit.Actions);
        Assert.StartsWith("attrition.scores.recalculated:", audit.Actions[0]);
    }

    [Fact]
    public void TenureMonths_Zero_When_Hired_Today_Or_Future()
    {
        var today = new DateOnly(2026, 4, 15);
        Assert.Equal(0, AttritionRiskCalculator.TenureMonths(today, today));
        Assert.Equal(0, AttritionRiskCalculator.TenureMonths(today.AddDays(30), today));
    }

    // ─────────────── köməkçilər ───────────────
    private static AttritionRiskUseCase MakeUc(
        StaticSignals provider, RecordingNotifier notifier,
        FakeRepo? repo = null, CapturingAudit? audit = null)
    {
        return new AttritionRiskUseCase(
            provider,
            repo ?? new FakeRepo(),
            notifier,
            new StaticLimits(Weights, monthlyLeaveMinutesLimit: 600),
            new StaticClock(Now, TimeTrustLevel.ServerVerified),
            audit ?? new CapturingAudit(), AlwaysAllowPermissions.Instance);
    }

    private sealed class StaticSignals : IAttritionSignalProvider
    {
        private readonly IReadOnlyList<EmployeeAttritionSignals> _list;
        public StaticSignals(IReadOnlyList<EmployeeAttritionSignals> list) { _list = list; }
        public Task<IReadOnlyList<EmployeeAttritionSignals>> ListSignalsAsync(
            Guid tenantId, int windowMonths, DateOnly asOf, CancellationToken ct = default)
            => Task.FromResult(_list);
    }

    private sealed class FakeRepo : IAttritionRiskScoreRepository
    {
        private readonly Dictionary<Guid, AttritionRiskScore> _byEmp = new();
        public void Preload(AttritionRiskScore s) => _byEmp[s.EmployeeId] = s;
        public Task<AttritionRiskScore?> GetLatestForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
            => Task.FromResult(_byEmp.TryGetValue(employeeId, out var s) ? s : null);
        public Task SaveAsync(AttritionRiskScore score, CancellationToken ct = default)
        { _byEmp[score.EmployeeId] = score; return Task.CompletedTask; }
        public Task<IReadOnlyList<AttritionRiskScore>> ListLatestForTenantAsync(Guid tenantId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AttritionRiskScore>>(_byEmp.Values.ToList());
    }

    private sealed class RecordingNotifier : IAttritionRiskNotifier
    {
        public List<string> Calls { get; } = new();
        public Task NotifyStoreManagerAsync(Guid tenantId, Guid storeId, Guid employeeId, AttritionScoreResult result, CancellationToken ct = default)
        { Calls.Add("store"); return Task.CompletedTask; }
        public Task NotifyHrAdminBroadcastAsync(Guid tenantId, Guid employeeId, AttritionScoreResult result, CancellationToken ct = default)
        { Calls.Add("hr"); return Task.CompletedTask; }
    }

    private sealed class StaticLimits : IAttritionRiskLimits
    {
        private readonly AttritionWeights _w;
        private readonly int _leaveLimit;
        public StaticLimits(AttritionWeights w, int monthlyLeaveMinutesLimit)
        { _w = w; _leaveLimit = monthlyLeaveMinutesLimit; }
        public Task<AttritionWeights> GetWeightsAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(_w);
        public Task<int> GetMonthlyLeaveMinutesLimitAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(_leaveLimit);
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        private readonly TimeTrustLevel _trust;
        public StaticClock(DateTimeOffset t, TimeTrustLevel trust) { _t = t; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((_t, _trust));
    }

    private sealed class CapturingAudit : IAuditLog
    {
        public List<string> Actions { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        { Actions.Add(action); return Task.CompletedTask; }
    }
}
