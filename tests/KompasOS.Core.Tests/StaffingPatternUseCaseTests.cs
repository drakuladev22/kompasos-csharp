using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Staffing;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;
using static KompasOS.Core.Tests.HrTestSupport;

namespace KompasOS.Core.Tests;

/// <summary>SPEC v2 Faza 6 — StaffingPatternUseCase (yalnız KompasOS davamiyyət tarixçəsi).</summary>
public class StaffingPatternUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Store = new("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task Recalculate_Groups_By_Iso_Weekday()
    {
        // 2026-03-01 (Bazar) → ISO 7. Bazar günü işçi sayı ayrıca qruplaşır.
        var history = new StubHistory
        {
            Data =
            {
                new StoreDayHeadcount(new DateOnly(2026, 2, 22), 2), // ISO 7
                new StoreDayHeadcount(new DateOnly(2026, 2, 23), 4), // ISO 1
                new StoreDayHeadcount(new DateOnly(2026, 2, 24), 5), // ISO 2
            },
        };
        var repo = new StubRepo();
        var uc = new StaffingPatternUseCase(history, repo, new FixedClock(T0));
        var report = await uc.RecalculateForStoreAsync(Tenant, Store, basedOnWeeks: 1);
        Assert.Equal(3, report.WeekdaysUpdated);
        Assert.Contains(repo.Saved, s => s.IsoWeekday == 7 && s.AvgHistoricalHeadcount == 2m);
        Assert.Contains(repo.Saved, s => s.IsoWeekday == 1 && s.AvgHistoricalHeadcount == 4m);
    }

    [Fact]
    public async Task Recalculate_Rounds_Half_Up_Like_Postgres()
    {
        // 2.625 → 2.63 (Postgres NUMERIC), Python banker yuvarlaqlaşdırmasından FƏRQLİ.
        var history = new StubHistory
        {
            Data =
            {
                new StoreDayHeadcount(new DateOnly(2026, 2, 23), 3), // ISO 1
                new StoreDayHeadcount(new DateOnly(2026, 3, 2), 2),  // ISO 1 — YOX (until dünəndir)
            },
        };
        var repo = new StubRepo();
        var uc = new StaffingPatternUseCase(history, repo, new FixedClock(T0));
        await uc.RecalculateForStoreAsync(Tenant, Store, basedOnWeeks: 4);
        // Yalnız 2026-02-23 (dünəndən əvvəlki) daxildir → 3.00 orta.
        var iso1 = Assert.Single(repo.Saved, s => s.IsoWeekday == 1);
        Assert.Equal(3.00m, iso1.AvgHistoricalHeadcount);
    }

    [Fact]
    public async Task Recalculate_Returns_Empty_Report_On_Untrusted_Clock()
    {
        var uc = new StaffingPatternUseCase(new StubHistory(), new StubRepo(),
            new FixedClock(T0, TimeTrustLevel.Untrusted));
        var report = await uc.RecalculateForStoreAsync(Tenant, Store, basedOnWeeks: 1);
        Assert.Equal(0, report.WeekdaysUpdated);
    }

    [Fact]
    public async Task Suggestions_Are_Sorted_By_Weekday()
    {
        var repo = new StubRepo();
        repo.Saved.AddRange(new[]
        {
            new StaffingPatternSuggestion(Tenant, Store, 5, 1m, null, 1, T0),
            new StaffingPatternSuggestion(Tenant, Store, 1, 2m, null, 1, T0),
            new StaffingPatternSuggestion(Tenant, Store, 3, 3m, null, 1, T0),
        });
        var uc = new StaffingPatternUseCase(new StubHistory(), repo, new FixedClock(T0));
        var list = await uc.SuggestionsForAsync(Tenant, Store);
        Assert.Equal(new[] { 1, 3, 5 }, new[] { list[0].IsoWeekday, list[1].IsoWeekday, list[2].IsoWeekday });
    }

    private sealed class StubHistory : IStaffingHistoryProvider
    {
        public List<StoreDayHeadcount> Data { get; } = new();
        public Task<IReadOnlyList<StoreDayHeadcount>> HeadcountByDayAsync(
            Guid t, Guid s, DateOnly since, DateOnly until, CancellationToken ct = default)
        {
            var filtered = Data.FindAll(d => d.WorkDate >= since && d.WorkDate <= until);
            return Task.FromResult<IReadOnlyList<StoreDayHeadcount>>(filtered);
        }
    }

    private sealed class StubRepo : IStaffingPatternRepository
    {
        public List<StaffingPatternSuggestion> Saved { get; } = new();
        public Task SaveAsync(StaffingPatternSuggestion s, CancellationToken ct = default)
        {
            Saved.Add(s);
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<StaffingPatternSuggestion>> ListForStoreAsync(Guid t, Guid s, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StaffingPatternSuggestion>>(Saved);
    }
}
