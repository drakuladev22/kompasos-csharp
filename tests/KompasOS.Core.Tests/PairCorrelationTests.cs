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

public class PairCorrelationTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Store = Guid.NewGuid();
    private static readonly Guid OtherStore = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 4, 15, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Single_Employee_Returns_Nothing()
    {
        var alice = Guid.NewGuid();
        var findings = PairCorrelationAnalyzer.FindPairs(
            Enumerable.Range(0, 10).Select(i => new EmployeeDailyCheckIn(
                alice, new DateOnly(2026, 4, i + 1), Store, 540)),
            minSharedDays: 3, syncMinutes: 15, thresholdPercent: 60);

        Assert.Empty(findings);
    }

    [Fact]
    public void Threshold_Exceeded_Produces_Finding()
    {
        var alice = new Guid("11111111-0000-0000-0000-000000000000");
        var bob   = new Guid("22222222-0000-0000-0000-000000000000");
        var checkIns = new List<EmployeeDailyCheckIn>();
        for (int d = 0; d < 20; d++)
        {
            var day = new DateOnly(2026, 3, d + 1);
            checkIns.Add(new EmployeeDailyCheckIn(alice, day, Store, 540));
            checkIns.Add(new EmployeeDailyCheckIn(bob,   day, Store, 545));   // 5 dəq fərq
        }

        var findings = PairCorrelationAnalyzer.FindPairs(
            checkIns, minSharedDays: 5, syncMinutes: 15, thresholdPercent: 60);

        var f = Assert.Single(findings);
        Assert.Equal(alice, f.LeftEmployeeId);
        Assert.Equal(bob, f.RightEmployeeId);
        Assert.Equal(20, f.SharedDays);
        Assert.Equal(20, f.SyncDays);
        Assert.Equal(100d, f.SyncSharePercent);
    }

    [Fact]
    public void Different_Store_Days_Do_Not_Count_As_Shared()
    {
        var alice = new Guid("11111111-0000-0000-0000-000000000000");
        var bob   = new Guid("22222222-0000-0000-0000-000000000000");
        var checkIns = new List<EmployeeDailyCheckIn>();
        for (int d = 0; d < 20; d++)
        {
            var day = new DateOnly(2026, 3, d + 1);
            checkIns.Add(new EmployeeDailyCheckIn(alice, day, Store, 540));
            checkIns.Add(new EmployeeDailyCheckIn(bob,   day, OtherStore, 545));
        }

        var findings = PairCorrelationAnalyzer.FindPairs(
            checkIns, minSharedDays: 3, syncMinutes: 15, thresholdPercent: 60);

        Assert.Empty(findings);
    }

    [Fact]
    public void Below_MinSharedDays_Returns_Nothing()
    {
        var alice = new Guid("11111111-0000-0000-0000-000000000000");
        var bob   = new Guid("22222222-0000-0000-0000-000000000000");
        var checkIns = new List<EmployeeDailyCheckIn>
        {
            new(alice, new DateOnly(2026, 3, 1), Store, 540),
            new(bob,   new DateOnly(2026, 3, 1), Store, 542),
            new(alice, new DateOnly(2026, 3, 2), Store, 540),
            new(bob,   new DateOnly(2026, 3, 2), Store, 542),
        };

        var findings = PairCorrelationAnalyzer.FindPairs(
            checkIns, minSharedDays: 5, syncMinutes: 15, thresholdPercent: 60);

        Assert.Empty(findings);
    }

    [Fact]
    public void Below_Threshold_Silently_Skipped()
    {
        var alice = new Guid("11111111-0000-0000-0000-000000000000");
        var bob   = new Guid("22222222-0000-0000-0000-000000000000");
        var checkIns = new List<EmployeeDailyCheckIn>();
        for (int d = 0; d < 10; d++)
        {
            var day = new DateOnly(2026, 3, d + 1);
            checkIns.Add(new EmployeeDailyCheckIn(alice, day, Store, 540));
            // Ancaq 3-ü sinxron; 7-si 60 dəqiqə fərq — 30% sinxronluk.
            checkIns.Add(new EmployeeDailyCheckIn(bob, day, Store, d < 3 ? 545 : 600));
        }

        var findings = PairCorrelationAnalyzer.FindPairs(
            checkIns, minSharedDays: 5, syncMinutes: 15, thresholdPercent: 60);

        Assert.Empty(findings);
    }

    [Fact]
    public async Task UseCase_Window_Ends_Yesterday()
    {
        var reader = new CaptureReader();
        var uc = new PairCorrelationUseCase(
            reader,
            new StaticLimits(new PairCorrelationSettings(60, 5, 15, WindowDays: 30)),
            new StaticClock(Now, TimeTrustLevel.ServerVerified));

        await uc.EvaluateAsync(Tenant);

        Assert.Equal(new DateOnly(2026, 4, 14), reader.LastUntil);
        Assert.Equal(new DateOnly(2026, 3, 16), reader.LastSince);
    }

    // ─────────────── köməkçilər ───────────────
    private sealed class CaptureReader : IPairCheckInHistoryReader
    {
        public DateOnly LastSince { get; private set; }
        public DateOnly LastUntil { get; private set; }
        public Task<IReadOnlyList<EmployeeDailyCheckIn>> ListCheckInsAsync(
            Guid tenantId, DateOnly since, DateOnly until, CancellationToken ct = default)
        {
            LastSince = since;
            LastUntil = until;
            return Task.FromResult<IReadOnlyList<EmployeeDailyCheckIn>>(Array.Empty<EmployeeDailyCheckIn>());
        }
    }

    private sealed class StaticLimits : IPairCorrelationLimits
    {
        private readonly PairCorrelationSettings _s;
        public StaticLimits(PairCorrelationSettings s) { _s = s; }
        public Task<PairCorrelationSettings> LoadAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(_s);
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        private readonly TimeTrustLevel _trust;
        public StaticClock(DateTimeOffset t, TimeTrustLevel trust) { _t = t; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((_t, _trust));
    }
}
