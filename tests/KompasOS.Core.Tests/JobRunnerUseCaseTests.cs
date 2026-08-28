using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Jobs;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

public class JobRunnerUseCaseTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTimeOffset Now9am = new(2026, 5, 1, 9, 12, 0, TimeSpan.Zero);
    private static readonly JobRunnerSettings DefaultSettings = new(
        NightlyHour: 3, LeaseMinutes: 30, MaxAttempts: 3, PollIntervalMinutes: 15);

    [Fact]
    public void Empty_Instance_Id_Rejected()
    {
        Assert.Throws<SchedulerException>(() =>
            new JobRunnerUseCase(new FakeRepo(), new StaticLimits(DefaultSettings),
                new StaticClock(Now9am, TimeTrustLevel.ServerVerified), new CapturingAudit(),
                instanceId: "   "));
    }

    [Fact]
    public void Duplicate_Registration_Rejected()
    {
        var runner = MakeRunner(new FakeRepo());
        var job = new ScheduledJob("NIGHTLY_BACKUP", (_, _) => Task.FromResult<string?>(null),
            JobCadence.Daily, JobWeight.Heavy);
        runner.Register(job);
        Assert.Throws<DuplicateJobException>(() => runner.Register(job));
    }

    [Fact]
    public void SlotFor_Daily_Before_NightlyHour_Uses_Yesterday()
    {
        // 09:12-də 03:00 slotu — həmin gündür.
        var slot = JobRunnerUseCase.SlotFor(JobCadence.Daily, Now9am, nightlyHour: 3);
        Assert.Equal(new DateTimeOffset(2026, 5, 1, 3, 0, 0, TimeSpan.Zero), slot);

        // 02:00-də — dünənin 03:00 slotu (hələ çatmayıb).
        var early = new DateTimeOffset(2026, 5, 1, 2, 0, 0, TimeSpan.Zero);
        var slot2 = JobRunnerUseCase.SlotFor(JobCadence.Daily, early, nightlyHour: 3);
        Assert.Equal(new DateTimeOffset(2026, 4, 30, 3, 0, 0, TimeSpan.Zero), slot2);

        // Sərhəd — TAM 03:00:00 slot BUGÜNKÜDÜR (< müqayisəsi).
        var edge = new DateTimeOffset(2026, 5, 1, 3, 0, 0, TimeSpan.Zero);
        var slot3 = JobRunnerUseCase.SlotFor(JobCadence.Daily, edge, nightlyHour: 3);
        Assert.Equal(edge, slot3);
    }

    [Fact]
    public void SlotFor_Hourly_Rounds_Down_To_Hour_Boundary()
    {
        var slot = JobRunnerUseCase.SlotFor(JobCadence.Hourly, Now9am, nightlyHour: 3);
        Assert.Equal(new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero), slot);
    }

    [Fact]
    public async Task Heavy_Job_Skipped_When_IncludeHeavy_False()
    {
        var repo = new FakeRepo();
        var runner = MakeRunner(repo);
        runner.Register(new ScheduledJob("BACKUP", (_, _) => Task.FromResult<string?>("ok"),
            JobCadence.Daily, JobWeight.Heavy));

        var report = await runner.RunDueAsync(Tenant, includeHeavy: false);

        var outcome = Assert.Single(report.Outcomes);
        Assert.Equal(JobOutcomeState.SkippedHeavy, outcome.State);
        Assert.False(repo.WasAcquired);
    }

    [Fact]
    public async Task Failed_Job_Does_Not_Stop_Dovre()
    {
        var repo = new FakeRepo();
        var runner = MakeRunner(repo);
        runner.Register(new ScheduledJob("BAD", (_, _) => throw new InvalidOperationException("boom"),
            JobCadence.Daily, JobWeight.Light));
        runner.Register(new ScheduledJob("GOOD", (_, _) => Task.FromResult<string?>("ok"),
            JobCadence.Daily, JobWeight.Light));

        var report = await runner.RunDueAsync(Tenant, includeHeavy: true);

        Assert.Equal(2, report.Outcomes.Count);
        Assert.Contains(report.Outcomes, o => o.State == JobOutcomeState.Failed && o.JobKey == "BAD");
        Assert.Contains(report.Outcomes, o => o.State == JobOutcomeState.Succeeded && o.JobKey == "GOOD");
    }

    [Fact]
    public async Task NotAcquired_When_Lease_Rejects()
    {
        var repo = new FakeRepo { CanAcquire = false };
        var runner = MakeRunner(repo);
        var wasCalled = false;
        runner.Register(new ScheduledJob("A",
            (_, _) => { wasCalled = true; return Task.FromResult<string?>("x"); },
            JobCadence.Daily, JobWeight.Light));

        var report = await runner.RunDueAsync(Tenant, includeHeavy: true);

        var o = Assert.Single(report.Outcomes);
        Assert.Equal(JobOutcomeState.NotAcquired, o.State);
        Assert.False(wasCalled);
    }

    [Fact]
    public async Task Disabled_Job_Never_Runs()
    {
        var repo = new FakeRepo();
        var runner = MakeRunner(repo);
        runner.Register(new ScheduledJob("A", (_, _) => Task.FromResult<string?>("x"),
            JobCadence.Daily, JobWeight.Light, Enabled: false));

        var report = await runner.RunDueAsync(Tenant, includeHeavy: true);

        var o = Assert.Single(report.Outcomes);
        Assert.Equal(JobOutcomeState.Disabled, o.State);
        Assert.False(repo.WasAcquired);
    }

    [Fact]
    public async Task Aggregate_Audit_Only_When_Executed()
    {
        var repo = new FakeRepo { CanAcquire = false };
        var audit = new CapturingAudit();
        var runner = MakeRunner(repo, audit);
        runner.Register(new ScheduledJob("A", (_, _) => Task.FromResult<string?>("x"),
            JobCadence.Daily, JobWeight.Light));

        await runner.RunDueAsync(Tenant, includeHeavy: true);
        Assert.Empty(audit.Actions);   // heç bir iş icra olunmadı — audit yoxdur
    }

    // ─────────────── köməkçilər ───────────────
    private static JobRunnerUseCase MakeRunner(FakeRepo repo, CapturingAudit? audit = null)
        => new(repo, new StaticLimits(DefaultSettings),
               new StaticClock(Now9am, TimeTrustLevel.ServerVerified),
               audit ?? new CapturingAudit(),
               instanceId: "TEST-1");

    private sealed class FakeRepo : IScheduledJobRepository
    {
        public bool CanAcquire { get; set; } = true;
        public bool WasAcquired { get; private set; }
        public List<(string Key, JobOutcomeState State)> Marks { get; } = new();

        public Task<bool> AcquireAsync(Guid tenantId, string jobKey, DateTimeOffset scheduledFor,
            string instanceId, DateTimeOffset now, DateTimeOffset leasedUntil, int maxAttempts, CancellationToken ct = default)
        {
            if (!CanAcquire) return Task.FromResult(false);
            WasAcquired = true;
            return Task.FromResult(true);
        }
        public Task<bool> MarkSucceededAsync(Guid tenantId, string jobKey, DateTimeOffset scheduledFor,
            string instanceId, DateTimeOffset finishedAt, string? resultDetail, CancellationToken ct = default)
        { Marks.Add((jobKey, JobOutcomeState.Succeeded)); return Task.FromResult(true); }
        public Task<bool> MarkFailedAsync(Guid tenantId, string jobKey, DateTimeOffset scheduledFor,
            string instanceId, DateTimeOffset finishedAt, string error, CancellationToken ct = default)
        { Marks.Add((jobKey, JobOutcomeState.Failed)); return Task.FromResult(true); }
    }

    private sealed class StaticLimits : IJobRunnerLimits
    {
        private readonly JobRunnerSettings _s;
        public StaticLimits(JobRunnerSettings s) { _s = s; }
        public Task<JobRunnerSettings> LoadAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(_s);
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
