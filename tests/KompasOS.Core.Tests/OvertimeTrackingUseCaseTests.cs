using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Overtime;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC kompasos11.md Faza 6 — <see cref="OvertimeTrackingUseCase"/>.
/// Kritik invariantlar:
/// (1) sadə gündəlik aşım = max(0, actual - norm);
/// (2) həftəlik pay MAX-la birləşir (SUM DEYİL) — eyni saat iki sətirdə hesablanmır;
/// (3) idempotentlik — həmin gün sətri «artıq yazılmış» sayılmır;
/// (4) can_view_employee_reports oxunmaqda tələb olunur;
/// (5) hədddən böyük aşım varsa bildiriş bir dəfə göndərilir.
/// </summary>
public class OvertimeTrackingUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Store = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Emp = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Actor = new("44444444-4444-4444-4444-444444444444");

    [Fact]
    public async Task Daily_Over_Only_When_Actual_Exceeds_Norm()
    {
        var provider = new SpyProvider();
        provider.SpansByDay[new DateOnly(2026, 3, 4)] = new List<WorkedSpan>
        {
            new(Emp, new DateOnly(2026, 3, 4), 10m, IsMeasurable: true),
        };
        var log = new InMemoryLog();
        var uc = MakeUc(log: log, provider: provider);

        var report = await uc.RecordForDayAsync(Tenant, Store, new DateOnly(2026, 3, 4),
            dailyNormHours: 8m, weeklyNormHours: 40m, notifyThresholdHours: 100m);

        var record = Assert.Single(report.Records);
        Assert.Equal(2m, record.HoursOverNorm);
    }

    [Fact]
    public async Task Weekly_Share_Adds_On_Top_But_Max_Not_Sum()
    {
        // Həftədə əvvəlki günlərdə 30 saat işlənib, 0 aşım (norm=8/day iddiası pozulmur).
        // Bugünkü 12 saat: dailyOver=4, weekActual=42, weekOver=2, weeklyShare=2 → nəticə=max(4,2)=4.
        var provider = new SpyProvider();
        provider.SpansByDay[new DateOnly(2026, 3, 6)] = new List<WorkedSpan>
        {
            new(Emp, new DateOnly(2026, 3, 6), 12m, IsMeasurable: true),
        };
        var log = new InMemoryLog();
        // Həftənin əvvəlki günləri (Bazar ertəsi-3.2, ..., Cümə-3.6):
        //   3.2: 8, 3.3: 8, 3.4: 6, 3.5: 8 — cəm 30.
        var week = new DateOnly(2026, 3, 6);
        var (weekStart, weekEnd) = OvertimeTrackingUseCase.IsoWeekBounds(week);
        // Insert other-day rows.
        var day = weekStart;
        foreach (var hrs in new[] { 8m, 8m, 6m, 8m })
        {
            await log.SaveAsync(new OvertimeRecord(Tenant, Emp, day, 8m, hrs, 0m, OvertimeSource.AutoAttendance));
            day = day.AddDays(1);
        }

        var uc = MakeUc(log: log, provider: provider);
        var report = await uc.RecordForDayAsync(Tenant, Store, week,
            dailyNormHours: 8m, weeklyNormHours: 40m, notifyThresholdHours: 100m);

        var record = Assert.Single(report.Records);
        Assert.Equal(4m, record.HoursOverNorm);
    }

    [Fact]
    public async Task Idempotent_Second_Run_Yields_Same_Result()
    {
        var provider = new SpyProvider();
        provider.SpansByDay[new DateOnly(2026, 3, 4)] = new List<WorkedSpan>
        {
            new(Emp, new DateOnly(2026, 3, 4), 10m, IsMeasurable: true),
        };
        var log = new InMemoryLog();
        var uc = MakeUc(log: log, provider: provider);

        var first = await uc.RecordForDayAsync(Tenant, Store, new DateOnly(2026, 3, 4),
            dailyNormHours: 8m, weeklyNormHours: 40m, notifyThresholdHours: 100m);
        var second = await uc.RecordForDayAsync(Tenant, Store, new DateOnly(2026, 3, 4),
            dailyNormHours: 8m, weeklyNormHours: 40m, notifyThresholdHours: 100m);

        Assert.Equal(first.Records[0].HoursOverNorm, second.Records[0].HoursOverNorm);
    }

    [Fact]
    public async Task OvertimeForPeriod_Blocked_Without_Permission()
    {
        var uc = MakeUc(canView: false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.OvertimeForPeriodAsync(Tenant, Actor,
                new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31)));
    }

    [Fact]
    public async Task Notifier_Called_When_Threshold_Exceeded()
    {
        var provider = new SpyProvider();
        provider.SpansByDay[new DateOnly(2026, 3, 4)] = new List<WorkedSpan>
        {
            new(Emp, new DateOnly(2026, 3, 4), 12m, IsMeasurable: true),
        };
        var notifier = new SpyNotifier();
        var uc = MakeUc(notifier: notifier, provider: provider);

        var report = await uc.RecordForDayAsync(Tenant, Store, new DateOnly(2026, 3, 4),
            dailyNormHours: 8m, weeklyNormHours: 40m, notifyThresholdHours: 2m);

        Assert.True(report.Notified);
        Assert.True(notifier.Called);
    }

    private static OvertimeTrackingUseCase MakeUc(
        IOvertimeLogRepository? log = null, IWorkedHoursProvider? provider = null,
        IOvertimeNotifier? notifier = null, bool canView = true,
        KompasOS.Core.Domain.Policies.ISystemLimits? limits = null)
    {
        var perms = canView ? FakePerms.WithFlag(Permission.CanViewEmployeeReports) : FakePerms.None();
        return new OvertimeTrackingUseCase(
            log ?? new InMemoryLog(),
            provider ?? new SpyProvider(),
            notifier ?? new SpyNotifier(),
            perms,
            new FakeClock(),
            new NoopAudit(),
            limits ?? new TunableSystemLimits());
    }

    private sealed class InMemoryLog : IOvertimeLogRepository
    {
        private readonly Dictionary<(Guid, DateOnly), OvertimeRecord> _store = new();
        public Task SaveAsync(OvertimeRecord r, CancellationToken ct = default)
        { _store[(r.EmployeeId, r.WorkDate)] = r; return Task.CompletedTask; }
        public Task<IReadOnlyList<OvertimeRecord>> ListForPeriodAsync(Guid t, DateOnly s, DateOnly e, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OvertimeRecord>>(_store.Values.Where(r => r.WorkDate >= s && r.WorkDate <= e).ToList());
        public Task<IReadOnlyList<OvertimeRecord>> ListForEmployeePeriodAsync(Guid t, Guid emp, DateOnly s, DateOnly e, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OvertimeRecord>>(_store.Values.Where(r => r.EmployeeId == emp && r.WorkDate >= s && r.WorkDate <= e).ToList());
    }

    private sealed class SpyProvider : IWorkedHoursProvider
    {
        public Dictionary<DateOnly, List<WorkedSpan>> SpansByDay { get; } = new();
        public Task<IReadOnlyList<WorkedSpan>> SpansForAsync(Guid store, DateOnly d, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WorkedSpan>>(SpansByDay.TryGetValue(d, out var l) ? l : new List<WorkedSpan>());
    }

    private sealed class SpyNotifier : IOvertimeNotifier
    {
        public bool Called { get; private set; }
        public Task NotifyOvertimeExceededAsync(Guid t, Guid s, DateOnly d, int count, decimal hrs, CancellationToken ct = default)
        { Called = true; return Task.CompletedTask; }
    }

    private sealed class FakePerms : IPermissionService
    {
        private readonly HashSet<Permission> _g;
        private FakePerms(HashSet<Permission> g) => _g = g;
        public static FakePerms None() => new(new());
        public static FakePerms WithFlag(Permission p) => new(new HashSet<Permission> { p });
        public Task<bool> HasPermissionAsync(Guid u, string key, CancellationToken ct = default) =>
            Task.FromResult(_g.Contains(PermissionCatalog.FromDbKey(key)));
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}
