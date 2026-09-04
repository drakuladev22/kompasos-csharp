using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.Reports;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// «Premiya və Cərimə» hesabatının SAHİBKAR PAYI sütunları (J/K/L).
/// <para>
/// Ən vacib qayda burada yoxlanılır: bölgü işçidən tutulan məbləği DƏYİŞMİR.
/// G sütunu (<c>TotalFineAmount</c>) faiz nə olursa-olsun eyni qalmalıdır — əks halda
/// parametr sükutla cəriməni artıran/azaldan gizli çarpana çevrilərdi.
/// </para>
/// </summary>
public class BonusPenaltyShareTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Store = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Share_Columns_Split_Total_Without_Changing_It()
    {
        var uc = MakeUc();
        var hr = MakeEmployee(SystemRole.HrAdmin);
        var emp = Guid.NewGuid();
        var fine = ExportableFine(emp, 100m, hr.Id);

        var selection = await uc.BuildBonusPenaltyAsync(
            hr, Facts(emp), new[] { fine }, FineSharePolicy.From(70m));

        var row = Assert.Single(selection.Rows);
        Assert.Equal(100m, row.TotalFineAmount);      // G — DƏYİŞMƏYİB
        Assert.Equal(70m, row.OwnerSharePercent);     // J
        Assert.Equal(70m, row.OwnerShareAmount);      // K
        Assert.Equal(30m, row.RemainderAmount);       // L
    }

    [Fact]
    public async Task Total_Fine_Amount_Is_Identical_Whatever_The_Percent_Is()
    {
        var hr = MakeEmployee(SystemRole.HrAdmin);
        var emp = Guid.NewGuid();

        decimal[] percents = { 0m, 25m, 70m, 100m };
        foreach (var p in percents)
        {
            var uc = MakeUc();
            var selection = await uc.BuildBonusPenaltyAsync(
                hr, Facts(emp), new[] { ExportableFine(emp, 137.77m, hr.Id) }, FineSharePolicy.From(p));

            var row = Assert.Single(selection.Rows);
            Assert.Equal(137.77m, row.TotalFineAmount);
            Assert.Equal(row.TotalFineAmount, row.OwnerShareAmount + row.RemainderAmount);
        }
    }

    [Fact]
    public async Task Split_Is_Computed_On_The_Row_Total_Not_Per_Fine()
    {
        // Üç cərimə: 33.33 + 33.33 + 33.34 = 100.00.
        // Cərimə-cərimə bölsəydik: 23.331→23.33, 23.331→23.33, 23.338→23.34 = 69.99 ≠ 70.00.
        // Sətir cəmi üzərində bölgü 70.00 verir və K + L = G qorunur.
        var uc = MakeUc();
        var hr = MakeEmployee(SystemRole.HrAdmin);
        var emp = Guid.NewGuid();
        var fines = new[]
        {
            ExportableFine(emp, 33.33m, hr.Id),
            ExportableFine(emp, 33.33m, hr.Id),
            ExportableFine(emp, 33.34m, hr.Id),
        };

        var selection = await uc.BuildBonusPenaltyAsync(hr, Facts(emp), fines, FineSharePolicy.From(70m));

        var row = Assert.Single(selection.Rows);
        Assert.Equal(3, row.ConfirmedFineCount);
        Assert.Equal(100.00m, row.TotalFineAmount);
        Assert.Equal(70.00m, row.OwnerShareAmount);
        Assert.Equal(30.00m, row.RemainderAmount);
    }

    [Fact]
    public async Task Deferred_Fines_Are_Excluded_From_The_Share_Too()
    {
        // Etiraz pəncərəsi açıq cərimə G sütununa düşmür — deməli sahibkar payına da
        // düşməməlidir. Əks halda hələ mübahisəli pul artıq bölünmüş göstərilərdi.
        var uc = MakeUc();
        var hr = MakeEmployee(SystemRole.HrAdmin);
        var emp = Guid.NewGuid();
        var open = Fine.Issue(Guid.NewGuid(), Tenant, emp, Store, FineSource.AutoDelay,
            new Money(500m), Now.AddDays(-1), leaveRequestId: Guid.NewGuid());
        open.Publish(hr.Id, Now.AddHours(-1));   // pəncərə hələ açıq

        var selection = await uc.BuildBonusPenaltyAsync(
            hr, Facts(emp), new[] { open }, FineSharePolicy.From(70m));

        var row = Assert.Single(selection.Rows);
        Assert.Equal(0m, row.TotalFineAmount);
        Assert.Equal(0m, row.OwnerShareAmount);
        Assert.Equal(0m, row.RemainderAmount);
        Assert.Equal(1, selection.DeferredFineCount);
    }

    [Fact]
    public async Task Policy_Falls_Back_To_Tenant_Root_Parameter_When_Not_Passed()
    {
        // Çağıran siyasət ötürməyəndə tenant-in FINE_OWNER_SHARE_PERCENT dəyəri oxunur.
        var uc = MakeUc(ownerSharePercent: 40m);
        var hr = MakeEmployee(SystemRole.HrAdmin);
        var emp = Guid.NewGuid();

        var selection = await uc.BuildBonusPenaltyAsync(
            hr, Facts(emp), new[] { ExportableFine(emp, 200m, hr.Id) });

        var row = Assert.Single(selection.Rows);
        Assert.Equal(40m, row.OwnerSharePercent);
        Assert.Equal(80m, row.OwnerShareAmount);
        Assert.Equal(120m, row.RemainderAmount);
        Assert.True(selection.SharePolicy.IsConfigured);
    }

    [Fact]
    public async Task Selection_Totals_Aggregate_Every_Employee()
    {
        var uc = MakeUc();
        var hr = MakeEmployee(SystemRole.HrAdmin);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var facts = new[]
        {
            new EmployeeSalesFacts(a, "Ali", "Mağaza 1", 1000m, 5),
            new EmployeeSalesFacts(b, "Vəli", "Mağaza 1", 2000m, 9),
        };
        var fines = new[] { ExportableFine(a, 100m, hr.Id), ExportableFine(b, 50m, hr.Id) };

        var selection = await uc.BuildBonusPenaltyAsync(hr, facts, fines, FineSharePolicy.From(70m));

        Assert.Equal(150m, selection.TotalFineAmount);
        Assert.Equal(105m, selection.TotalOwnerShare);   // 70 + 35
    }

    [Fact]
    public async Task Zero_Percent_Leaves_Whole_Amount_As_Remainder()
    {
        var uc = MakeUc(ownerSharePercent: 0m);
        var hr = MakeEmployee(SystemRole.HrAdmin);
        var emp = Guid.NewGuid();

        var selection = await uc.BuildBonusPenaltyAsync(
            hr, Facts(emp), new[] { ExportableFine(emp, 90m, hr.Id) });

        var row = Assert.Single(selection.Rows);
        Assert.Equal(0m, row.OwnerShareAmount);
        Assert.Equal(90m, row.RemainderAmount);
        Assert.False(selection.SharePolicy.IsConfigured);
    }

    // ─────────────── ixrac işarəsinin DAVAMLILIĞI ───────────────

    [Fact]
    public async Task MarkExported_Persists_Every_Fine_To_The_Repository()
    {
        // BUG FIX REQRESSİYASI: əvvəl `MarkExportedAsync` `exported_period`-i YALNIZ yaddaşdakı
        // aqreqatda qoyurdu. DB cəriməni hələ «tutulmamış» görürdü → növbəti ayın hesabatı EYNİ
        // cərimələri yenidən daxil edərdi (İKİQAT TUTMA), audit-də isə «işarələndi» yazısı dururdu.
        var repo = new RecordingFineRepo();
        var uc = MakeUc(fineRepo: repo);
        var hr = MakeEmployee(SystemRole.HrAdmin);
        var emp = Guid.NewGuid();
        var fine = ExportableFine(emp, 100m, hr.Id);

        var selection = await uc.BuildBonusPenaltyAsync(hr, Facts(emp), new[] { fine });
        var result = await uc.MarkExportedAsync(Tenant, selection, "2026-04");

        Assert.Equal(1, result.Persisted);
        Assert.True(result.IsComplete);
        Assert.Equal("2026-04", fine.ExportedPeriod);
        Assert.Single(repo.Saved);                       // ← bazaya HƏQİQƏTƏN yazılıb
        Assert.Equal(Tenant, repo.LastScope!.TenantId);  // ← düzgün tenant scope ilə
    }

    [Fact]
    public async Task Failed_Persist_Is_Reported_Not_Swallowed()
    {
        // Bir sətir yazılmasa: istisna yuxarı atılmır (qalanları itməsin), LAKİN sükutla da
        // udulmur — sayılır, ID-si qaytarılır və istifadəçiyə göstəriləcək mətn hazırlanır.
        var repo = new RecordingFineRepo { FailAll = true };
        var uc = MakeUc(fineRepo: repo);
        var hr = MakeEmployee(SystemRole.HrAdmin);
        var emp = Guid.NewGuid();
        var fine = ExportableFine(emp, 100m, hr.Id);

        var selection = await uc.BuildBonusPenaltyAsync(hr, Facts(emp), new[] { fine });
        var result = await uc.MarkExportedAsync(Tenant, selection, "2026-04");

        Assert.Equal(0, result.Persisted);
        Assert.False(result.IsComplete);
        Assert.Equal(fine.Id, Assert.Single(result.NotPersisted));
        Assert.Contains("YENİDƏN görünəcək", result.WarningAz());
    }

    [Fact]
    public async Task One_Bad_Fine_Does_Not_Abort_The_Others()
    {
        // Dövrə yarıda kəsilsəydi, ondan sonrakı cərimələr nə işarələnər, nə də hesabatda
        // görünərdi — və hansının hansı olduğu bilinməzdi.
        var hr = MakeEmployee(SystemRole.HrAdmin);
        var emp = Guid.NewGuid();
        var good1 = ExportableFine(emp, 10m, hr.Id);
        var bad = ExportableFine(emp, 20m, hr.Id);
        var good2 = ExportableFine(emp, 30m, hr.Id);

        var repo = new RecordingFineRepo { FailFor = bad.Id };
        var uc = MakeUc(fineRepo: repo);

        var selection = await uc.BuildBonusPenaltyAsync(hr, Facts(emp), new[] { good1, bad, good2 });
        var result = await uc.MarkExportedAsync(Tenant, selection, "2026-04");

        Assert.Equal(2, result.Persisted);
        Assert.Equal(bad.Id, Assert.Single(result.NotPersisted));
        Assert.Equal(2, repo.Saved.Count);
    }

    // ─────────────── köməkçilər ───────────────

    private static EmployeeSalesFacts[] Facts(Guid employeeId)
        => new[] { new EmployeeSalesFacts(employeeId, "Ali", "Mağaza 1", 1000m, 5) };

    /// <summary>Nəşr olunmuş, pəncərəsi bağlanmış, etirazsız cərimə — export-a düşür.</summary>
    private static Fine ExportableFine(Guid employeeId, decimal amount, Guid reviewer)
    {
        var fine = Fine.Issue(Guid.NewGuid(), Tenant, employeeId, Store, FineSource.AutoDelay,
            new Money(amount), Now.AddDays(-6), leaveRequestId: Guid.NewGuid());
        fine.Publish(reviewer, Now.AddHours(-100));   // 100 saat > 72 → pəncərə bağlı
        return fine;
    }

    private static ReportingUseCase MakeUc(decimal ownerSharePercent = 0m, IFineRepository? fineRepo = null)
        => new(new StaticLimits(60, ownerSharePercent), new NullAudit(),
               new StaticClock(Now, TimeTrustLevel.ServerVerified),
               fineRepo ?? new NullFineRepo());

    private static Employee MakeEmployee(SystemRole role)
        => new(Guid.NewGuid(), Tenant, Position.CreateSystemRole(role),
               new EmployeeName("T", role.ToString()), storeId: Store, hasPin: true);

    private sealed class StaticLimits : IReportingLimits
    {
        private readonly int _max;
        private readonly decimal _share;
        public StaticLimits(int max, decimal share) { _max = max; _share = share; }
        public Task<int> GetMaxRangeDaysAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(_max);
        public Task<decimal> GetFineOwnerSharePercentAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(_share);
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        private readonly TimeTrustLevel _trust;
        public StaticClock(DateTimeOffset t, TimeTrustLevel trust) { _t = t; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((_t, _trust));
    }

    /// <summary>Nəyin SAXLANILDIĞINI qeyd edir; seçmə uğursuzluq imitasiyası edə bilir.</summary>
    private sealed class RecordingFineRepo : IFineRepository
    {
        public List<Fine> Saved { get; } = new();
        public TenantScope? LastScope { get; private set; }
        public bool FailAll { get; init; }
        public Guid? FailFor { get; init; }

        public Task<Fine?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid tenantId, Guid key, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid tenantId, Guid storeId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());

        public Task SaveAsync(Fine fine, CancellationToken ct = default) => SaveAsync(TenantScope.Create(Tenant), fine, ct);

        public Task SaveAsync(TenantScope scope, Fine fine, CancellationToken ct = default)
        {
            if (FailAll || FailFor == fine.Id)
                throw new InvalidOperationException("İmitasiya edilmiş DB xətası.");
            LastScope = scope;
            Saved.Add(fine);
            return Task.CompletedTask;
        }
    }

    private sealed class NullFineRepo : IFineRepository
    {
        public Task<Fine?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid tenantId, Guid key, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid tenantId, Guid storeId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());
        public Task SaveAsync(Fine fine, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NullAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
