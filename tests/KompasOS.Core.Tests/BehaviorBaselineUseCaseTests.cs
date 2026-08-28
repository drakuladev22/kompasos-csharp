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

public class BehaviorBaselineUseCaseTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 4, 15, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Window_Excludes_Today_Ends_Yesterday()
    {
        var reader = new CaptureReader(Array.Empty<CheckInObservation>());
        var uc = MakeUc(reader, windowDays: 30);

        var report = await uc.RecalculateAllAsync(Tenant);

        Assert.Equal(new DateOnly(2026, 4, 14), report.Until);
        Assert.Equal(new DateOnly(2026, 3, 16), report.Since);
    }

    [Fact]
    public async Task Employee_With_No_Observations_Not_Written()
    {
        var reader = new CaptureReader(Array.Empty<CheckInObservation>());
        var repo = new FakeRepo();
        var uc = MakeUc(reader, repo: repo);

        var report = await uc.RecalculateAllAsync(Tenant);

        Assert.Equal(0, report.EmployeesUpdated);
        Assert.Empty(repo.Saved);
    }

    [Fact]
    public async Task Average_And_Stddev_Computed()
    {
        var emp = Guid.NewGuid();
        var reader = new CaptureReader(new[]
        {
            new CheckInObservation(emp, null, Now, 540d),   // 09:00
            new CheckInObservation(emp, null, Now, 555d),   // 09:15
            new CheckInObservation(emp, null, Now, 570d),   // 09:30
        });
        var repo = new FakeRepo();
        var uc = MakeUc(reader, repo: repo);

        await uc.RecalculateAllAsync(Tenant);

        var b = Assert.Single(repo.Saved);
        Assert.Equal(555d, b.AvgCheckinMinutes);
        Assert.Equal(15d, b.StddevMinutes);
        Assert.Equal(3, b.SampleSize);
    }

    [Fact]
    public async Task Single_Observation_Has_Zero_Stddev()
    {
        var emp = Guid.NewGuid();
        var reader = new CaptureReader(new[]
        {
            new CheckInObservation(emp, null, Now, 540d),
        });
        var repo = new FakeRepo();
        var uc = MakeUc(reader, repo: repo);

        await uc.RecalculateAllAsync(Tenant);

        var b = Assert.Single(repo.Saved);
        Assert.Equal(0d, b.StddevMinutes);
        Assert.Equal(1, b.SampleSize);
    }

    [Fact]
    public async Task Aggregate_Audit_Row_Written()
    {
        var reader = new CaptureReader(Array.Empty<CheckInObservation>());
        var audit = new CapturingAudit();
        var uc = MakeUc(reader, audit: audit);

        await uc.RecalculateAllAsync(Tenant);

        Assert.Contains(audit.Actions, a => a.StartsWith("behavior.baseline.recalculated:"));
        Assert.Single(audit.Actions);   // aqreqat, sətir-sətir yox
    }

    [Fact]
    public void Baseline_Rejects_Non_Utc()
    {
        Assert.Throws<ArgumentException>(() => new BehaviorBaseline(
            Tenant, Guid.NewGuid(), 540d, 15d, 3,
            new DateTimeOffset(2026, 4, 15, 9, 0, 0, TimeSpan.FromHours(4))));
    }

    [Fact]
    public void Baseline_Rejects_Zero_Sample_Size()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BehaviorBaseline(
            Tenant, Guid.NewGuid(), 540d, 0d, 0, Now));
    }

    // ─────────────── köməkçilər ───────────────
    private static BehaviorBaselineUseCase MakeUc(
        CaptureReader reader,
        FakeRepo? repo = null,
        int windowDays = 30,
        CapturingAudit? audit = null)
    {
        return new BehaviorBaselineUseCase(
            reader,
            repo ?? new FakeRepo(),
            new StaticLimits(windowDays),
            new StaticClock(Now, TimeTrustLevel.ServerVerified),
            audit ?? new CapturingAudit());
    }

    private sealed class CaptureReader : ICheckInHistoryReader
    {
        private readonly IReadOnlyList<CheckInObservation> _obs;
        public CaptureReader(IReadOnlyList<CheckInObservation> obs) { _obs = obs; }
        public Task<IReadOnlyList<CheckInObservation>> ListCheckInsAsync(
            Guid tenantId, DateOnly since, DateOnly until, CancellationToken ct = default)
            => Task.FromResult(_obs);
    }

    private sealed class FakeRepo : IBehaviorBaselineRepository
    {
        public List<BehaviorBaseline> Saved { get; } = new();
        public Task SaveAsync(BehaviorBaseline baseline, CancellationToken ct = default)
        { Saved.Add(baseline); return Task.CompletedTask; }
        public Task<IReadOnlyList<BehaviorBaseline>> ListForTenantAsync(Guid tenantId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<BehaviorBaseline>>(Saved);
    }

    private sealed class StaticLimits : IBehaviorBaselineLimits
    {
        private readonly int _days;
        public StaticLimits(int days) { _days = days; }
        public Task<int> GetWindowDaysAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(_days);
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
