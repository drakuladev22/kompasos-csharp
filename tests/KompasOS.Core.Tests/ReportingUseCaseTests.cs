using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Reports;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

public class ReportingUseCaseTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Store = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ReportPeriod_Rejects_Invalid_Month()
    {
        Assert.Throws<ReportPeriodException>(() => new ReportPeriod(2026, 13));
        Assert.Throws<ReportPeriodException>(() => new ReportPeriod(1999, 3));
    }

    [Fact]
    public void ReportRange_ForMonth_Full_Month_Key_Matches_Period()
    {
        var range = ReportRange.ForMonth(2026, 4);
        var period = new ReportPeriod(2026, 4);
        Assert.True(range.IsFullMonth);
        Assert.Equal(period.Key, range.Key);   // "2026-04"
        Assert.Equal(30, range.DayCount);
    }

    [Fact]
    public void ReportRange_Custom_Uses_Underscore_Key()
    {
        var range = new ReportRange(new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 15));
        Assert.False(range.IsFullMonth);
        Assert.Equal("2026-04-01_2026-04-15", range.Key);
        Assert.Equal(15, range.DayCount);
    }

    [Fact]
    public void ReportRange_End_Before_Start_Rejected()
    {
        Assert.Throws<ReportPeriodException>(() =>
            new ReportRange(new DateOnly(2026, 4, 15), new DateOnly(2026, 4, 1)));
    }

    [Fact]
    public async Task ResolveRange_Over_Limit_Throws_Specific_Exception()
    {
        var uc = MakeUc(maxRangeDays: 90);
        var ex = await Assert.ThrowsAsync<ReportRangeTooLongException>(() =>
            uc.ResolveRangeAsync(Tenant, new DateOnly(2026, 1, 1), new DateOnly(2026, 5, 1)));
        Assert.Equal(90, ex.Maximum);
        Assert.True(ex.DayCount > ex.Maximum);
    }

    [Fact]
    public async Task Attendance_Without_Permission_Rejected()
    {
        var uc = MakeUc();
        var seller = MakeEmployee(SystemRole.Seller);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.BuildMonthlyAttendanceRowsAsync(seller, Array.Empty<EmployeeAttendanceFacts>()));
    }

    [Fact]
    public async Task Bonus_Penalty_Skips_Fines_With_Open_Appeal_Window()
    {
        var uc = MakeUc();
        var hrAdmin = MakeEmployee(SystemRole.HrAdmin);
        var emp = Guid.NewGuid();
        // Cərimə indi issue edilir və publish - pəncərə açıq (Now = published + 0 saat).
        var openFine = Fine.Issue(Guid.NewGuid(), Tenant, emp, Store, FineSource.AutoDelay,
            new Money(100m), Now.AddDays(-1), leaveRequestId: Guid.NewGuid());
        openFine.Publish(hrAdmin.Id, Now.AddHours(-1));   // 71 saat qalıb (default 72)

        var facts = new[] { new EmployeeSalesFacts(emp, "Ali", "Store", 1000m, 5) };
        var selection = await uc.BuildBonusPenaltyAsync(hrAdmin, facts, new[] { openFine });

        var row = Assert.Single(selection.Rows);
        Assert.Equal(0, row.ConfirmedFineCount);   // pəncərə açıq — xaric
        Assert.Equal(1, row.OpenAppealCount);
        Assert.Equal(1, selection.DeferredFineCount);
    }

    [Fact]
    public async Task Bonus_Penalty_Includes_Fines_After_Window_Closed()
    {
        var uc = MakeUc();
        var hrAdmin = MakeEmployee(SystemRole.HrAdmin);
        var emp = Guid.NewGuid();
        var fine = Fine.Issue(Guid.NewGuid(), Tenant, emp, Store, FineSource.AutoDelay,
            new Money(100m), Now.AddDays(-5), leaveRequestId: Guid.NewGuid());
        fine.Publish(hrAdmin.Id, Now.AddHours(-100));   // 100 saat keçib > 72

        var facts = new[] { new EmployeeSalesFacts(emp, "Ali", "Store", 1000m, 5) };
        var selection = await uc.BuildBonusPenaltyAsync(hrAdmin, facts, new[] { fine });

        var row = Assert.Single(selection.Rows);
        Assert.Equal(1, row.ConfirmedFineCount);
        Assert.Equal(100m, row.TotalFineAmount);
        Assert.Single(selection.IncludedFines);
    }

    /// <summary>
    /// TAPINTI #4 — <b>etirazı qərarsız qalmış cərimə hesabatdan İZSİZ yox olurdu.</b>
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> təsnifat zənciri üç budaqlı idi və belə sətir HEÇ BİRİNƏ
    /// düşmürdü: <c>IsExportable</c> <c>HasOpenAppeal</c>-də kəsir, <c>ExportedPeriod</c>
    /// NULL, <c>IsAppealWindowOpen</c> isə pəncərə bitdiyi üçün <c>false</c>. Nəticədə
    /// cərimə nə tutulurdu, nə sayılırdı, nə də xəbərdarlıq verirdi — Excel faylının
    /// «Etiraz Pəncərəsi» sütunu həmin işçiyə «Bağlı» yazırdı, halbuki HR-də qərar
    /// gözləyən pul var idi.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_fine_with_an_undecided_appeal_is_counted_and_announced()
    {
        var uc = MakeUc();
        var hrAdmin = MakeEmployee(SystemRole.HrAdmin);
        var emp = Guid.NewGuid();

        // Pəncərə BAĞLIDIR (100 saat keçib), amma etiraz açıqdır və qərar verilməyib.
        var fine = Fine.Issue(Guid.NewGuid(), Tenant, emp, Store, FineSource.AutoDelay,
            new Money(100m), Now.AddDays(-5), leaveRequestId: Guid.NewGuid());
        fine.Publish(hrAdmin.Id, Now.AddHours(-100));
        fine.MarkAppealOpened();

        var facts = new[] { new EmployeeSalesFacts(emp, "Ali", "Store", 1000m, 5) };
        var selection = await uc.BuildBonusPenaltyAsync(hrAdmin, facts, new[] { fine });

        var row = Assert.Single(selection.Rows);
        Assert.Equal(0, row.ConfirmedFineCount);      // tutulmur — düzgün
        Assert.Equal(1, row.DisputedFineCount);       // AMMA sayılır — əvvəl 0 idi
        Assert.True(row.HasDisputedFines);
        Assert.False(row.HasDeferredFines);           // pəncərə açıq deyil, mübahisə var
        Assert.Equal(1, selection.DisputedFineCount);

        var notice = selection.OverlapNoticeAz();
        Assert.NotNull(notice);
        Assert.Contains("qərarsız", notice, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Bonus_Penalty_Already_Exported_Overlap_Counted_And_Notice_Built()
    {
        var uc = MakeUc();
        var hrAdmin = MakeEmployee(SystemRole.HrAdmin);
        var emp = Guid.NewGuid();
        var fine = Fine.Reconstitute(
            Guid.NewGuid(), Tenant, emp, Store, FineSource.AutoDelay,
            new Money(50m), Now.AddDays(-40),
            fineTypeId: null, leaveRequestId: Guid.NewGuid(), issuedBy: null,
            photoEvidenceUrl: null, idempotencyKey: null,
            status: FineStatus.Published, publishedAt: Now.AddDays(-40),
            reviewedBy: hrAdmin.Id, reviewDecisionReason: null,
            appealWindowClosesAt: Now.AddDays(-37),
            reversedBy: null, reversedAt: null, reversalReason: null,
            exportedPeriod: "2026-03",   // artıq tutulmuş
            reviewBatchId: null, hasOpenAppeal: false);

        var facts = new[] { new EmployeeSalesFacts(emp, "Ali", "Store", 1000m, 5) };
        var selection = await uc.BuildBonusPenaltyAsync(hrAdmin, facts, new[] { fine });

        Assert.Equal(1, selection.AlreadyExportedCount);
        Assert.Contains("2026-03", selection.AlreadyExportedPeriods);
        var notice = selection.OverlapNoticeAz();
        Assert.NotNull(notice);
        Assert.Contains("təkrar tutulmur", notice);
    }

    [Fact]
    public async Task MarkExported_Marks_All_Included_Fines()
    {
        var uc = MakeUc();
        var hrAdmin = MakeEmployee(SystemRole.HrAdmin);
        var emp = Guid.NewGuid();
        var fine = Fine.Issue(Guid.NewGuid(), Tenant, emp, Store, FineSource.AutoDelay,
            new Money(200m), Now.AddDays(-5), leaveRequestId: Guid.NewGuid());
        fine.Publish(hrAdmin.Id, Now.AddDays(-4));

        var facts = new[] { new EmployeeSalesFacts(emp, "Ali", "Store", 1000m, 5) };
        var selection = await uc.BuildBonusPenaltyAsync(hrAdmin, facts, new[] { fine });
        var result = await uc.MarkExportedAsync(Tenant, selection, "2026-04");

        Assert.Equal(1, result.Persisted);
        Assert.True(result.IsComplete);
        Assert.Null(result.WarningAz());
        Assert.Equal("2026-04", fine.ExportedPeriod);
    }

    // ─────────────── köməkçilər ───────────────
    private static ReportingUseCase MakeUc(int maxRangeDays = 60)
        => new(new StaticLimits(maxRangeDays), new CapturingAudit(),
               new StaticClock(Now, TimeTrustLevel.ServerVerified),
               new CountingFineRepo());

    private static Employee MakeEmployee(SystemRole role)
        => new(Guid.NewGuid(), Tenant, Position.CreateSystemRole(role),
               new EmployeeName("T", role.ToString()), storeId: Store, hasPin: true);

    private sealed class StaticLimits : IReportingLimits
    {
        private readonly int _max;
        public StaticLimits(int m) { _max = m; }
        public Task<int> GetMaxRangeDaysAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(_max);
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        private readonly TimeTrustLevel _trust;
        public StaticClock(DateTimeOffset t, TimeTrustLevel trust) { _t = t; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((_t, _trust));
    }

    /// <summary>`MarkExportedAsync`-in ixrac işarəsini SAXLADIĞINI yoxlamaq üçün —
    /// əvvəl işarə yalnız yaddaşda qalırdı və növbəti ay ikiqat tutma verirdi.</summary>
    private sealed class CountingFineRepo : IFineRepository
    {
        public List<Fine> Saved { get; } = new();
        public Task<Fine?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid tenantId, Guid key, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid tenantId, Guid storeId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());
        public Task SaveAsync(Fine fine, CancellationToken ct = default) { Saved.Add(fine); return Task.CompletedTask; }
    }

    private sealed class CapturingAudit : IAuditLog
    {
        public List<string> Actions { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        { Actions.Add(action); return Task.CompletedTask; }
    }
}
