using System;
using System.Linq;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Reports;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <see cref="InMemoryMonthlyReportFactsProvider"/> — aylıq hesabatın fakt mənbəyi.
/// <para>
/// <b>Niyə testlər InMemory üzərindədir:</b> yoxlanılan şeylər (tenant süzgəci, mağaza
/// süzgəci, aralığın hər iki ucunun daxil olması, Root scope-un rədd edilməsi) SQL-in
/// DAVRANIŞ müqaviləsidir, Postgres-in özünün deyil. InMemory implementasiya eyni
/// süzgəcləri C#-da təkrarlayır və <see cref="SupabaseMonthlyReportFactsProvider"/> ilə
/// eyni sıralama/COALESCE qərarlarını daşıyır — yəni bu testlər hər iki yolun paylaşdığı
/// qaydanı qoruyur, canlı Postgres tələb etmədən.
/// </para>
/// <para>
/// Postgres-ə xas hissələr (LATERAL plan, <c>fine_date</c> süzgəci, <c>information_schema</c>
/// kəşfi) real DB olmadan sübut edilə bilməz — onlar <see cref="SupabaseFineRepositoryTests"/>
/// ilə eyni DSN-əsaslı inteqrasiya yolundadır.
/// </para>
/// </summary>
public sealed class InMemoryMonthlyReportFactsProviderTests
{
    private static readonly Guid TenantA = Guid.NewGuid();
    private static readonly Guid TenantB = Guid.NewGuid();
    private static readonly Guid StoreOne = Guid.NewGuid();
    private static readonly Guid StoreTwo = Guid.NewGuid();

    private static TenantScope ScopeA => TenantScope.Create(TenantA);
    private static TenantScope ScopeB => TenantScope.Create(TenantB);

    private static readonly ReportRange April = ReportRange.ForMonth(2026, 4);

    // ─────────────── tenant izolyasiyası ───────────────

    [Fact]
    public async Task Attendance_Facts_Do_Not_Leak_Across_Tenants()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var aliceA = Guid.NewGuid();
        var bobB = Guid.NewGuid();
        provider.AddEmployee(TenantA, aliceA, "Aysel", "Aliyeva", StoreOne, "Mağaza 1", "Satıcı");
        provider.AddEmployee(TenantB, bobB, "Rəşad", "Bayramov", StoreOne, "Mağaza 1", "Satıcı");
        provider.AddAttendance(aliceA, new DateOnly(2026, 4, 10), verified: true);
        provider.AddAttendance(bobB, new DateOnly(2026, 4, 10), verified: true);

        var forA = await provider.LoadAttendanceFactsAsync(ScopeA, April);
        var forB = await provider.LoadAttendanceFactsAsync(ScopeB, April);

        Assert.Equal(new[] { aliceA }, forA.Select(f => f.EmployeeId).ToArray());
        Assert.Equal(new[] { bobB }, forB.Select(f => f.EmployeeId).ToArray());
    }

    [Fact]
    public async Task Sales_Facts_Do_Not_Leak_Across_Tenants()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var aliceA = Guid.NewGuid();
        var bobB = Guid.NewGuid();
        provider.AddEmployee(TenantA, aliceA, "Aysel", "Aliyeva", StoreOne, "Mağaza 1");
        provider.AddEmployee(TenantB, bobB, "Rəşad", "Bayramov", StoreOne, "Mağaza 1");
        provider.AddSale(aliceA, new DateOnly(2026, 4, 5), 100m);
        provider.AddSale(bobB, new DateOnly(2026, 4, 5), 999m);

        var forA = await provider.LoadSalesFactsAsync(ScopeA, April);

        var row = Assert.Single(forA);
        Assert.Equal(aliceA, row.EmployeeId);
        Assert.Equal(100m, row.GrossSales);
    }

    [Fact]
    public async Task Fines_Do_Not_Leak_Across_Tenants()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var employeeA = Guid.NewGuid();
        var employeeB = Guid.NewGuid();
        provider.AddFine(AutoDelayFine(TenantA, employeeA, StoreOne, new DateTimeOffset(2026, 4, 8, 12, 0, 0, TimeSpan.Zero)));
        provider.AddFine(AutoDelayFine(TenantB, employeeB, StoreOne, new DateTimeOffset(2026, 4, 8, 12, 0, 0, TimeSpan.Zero)));

        var forA = await provider.LoadFinesForRangeAsync(ScopeA, April);

        var fine = Assert.Single(forA);
        Assert.Equal(TenantA, fine.TenantId);
    }

    [Fact]
    public async Task Export_Notes_Do_Not_Leak_Across_Tenants()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var employeeA = Guid.NewGuid();
        var employeeB = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 4, 20, 8, 0, 0, TimeSpan.Zero);
        provider.AddExportCorrection(TenantA, employeeA, new DateOnly(2026, 4, 12), "QEYD", null, "A tenant qeydi", at);
        provider.AddExportCorrection(TenantB, employeeB, new DateOnly(2026, 4, 12), "QEYD", null, "B tenant qeydi", at);

        var forA = await provider.LoadExportNotesAsync(ScopeA, April);

        Assert.Equal(new[] { employeeA }, forA.Keys.ToArray());
        Assert.Equal("A tenant qeydi", forA[employeeA]);
    }

    // ─────────────── mağaza süzgəci ───────────────

    [Fact]
    public async Task Null_StoreIds_Returns_All_Stores_Of_Tenant()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var one = Guid.NewGuid();
        var two = Guid.NewGuid();
        provider.AddEmployee(TenantA, one, "Aysel", "Aliyeva", StoreOne, "Mağaza 1");
        provider.AddEmployee(TenantA, two, "Rəşad", "Bayramov", StoreTwo, "Mağaza 2");

        var facts = await provider.LoadAttendanceFactsAsync(ScopeA, April, storeIds: null);

        Assert.Equal(2, facts.Count);
    }

    [Fact]
    public async Task StoreIds_Filter_Keeps_Only_Those_Stores()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var one = Guid.NewGuid();
        var two = Guid.NewGuid();
        provider.AddEmployee(TenantA, one, "Aysel", "Aliyeva", StoreOne, "Mağaza 1");
        provider.AddEmployee(TenantA, two, "Rəşad", "Bayramov", StoreTwo, "Mağaza 2");

        var facts = await provider.LoadAttendanceFactsAsync(ScopeA, April, new[] { StoreTwo });

        var row = Assert.Single(facts);
        Assert.Equal(two, row.EmployeeId);
    }

    [Fact]
    public async Task StoreIds_Filter_Applies_To_Fines_Too()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var employee = Guid.NewGuid();
        var issuedAt = new DateTimeOffset(2026, 4, 8, 12, 0, 0, TimeSpan.Zero);
        provider.AddFine(AutoDelayFine(TenantA, employee, StoreOne, issuedAt));
        provider.AddFine(AutoDelayFine(TenantA, employee, StoreTwo, issuedAt));

        var onlyStoreOne = await provider.LoadFinesForRangeAsync(ScopeA, April, new[] { StoreOne });

        var fine = Assert.Single(onlyStoreOne);
        Assert.Equal(StoreOne, fine.StoreId);
    }

    /// <summary>
    /// BREND filtri: seçim bir neçə mağazanı əhatə edir və HAMISININ sətirləri gəlməlidir.
    /// «Enza Home» seçəndə bütün Enza filiallarının bir hesabata düşməsi məhz budur.
    /// </summary>
    [Fact]
    public async Task Several_StoreIds_Return_Rows_From_All_Of_Them()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var one = Guid.NewGuid();
        var two = Guid.NewGuid();
        var three = Guid.NewGuid();
        var storeThree = Guid.NewGuid();
        provider.AddEmployee(TenantA, one, "Aysel", "Aliyeva", StoreOne, "Mağaza 1");
        provider.AddEmployee(TenantA, two, "Rəşad", "Bayramov", StoreTwo, "Mağaza 2");
        provider.AddEmployee(TenantA, three, "Kənan", "Quliyev", storeThree, "Mağaza 3");

        var facts = await provider.LoadAttendanceFactsAsync(ScopeA, April, new[] { StoreOne, StoreTwo });

        Assert.Equal(2, facts.Count);
        Assert.DoesNotContain(facts, f => f.EmployeeId == three);
    }

    /// <summary>
    /// <b>BOŞ massiv «hamısı» DEYİL.</b> Bu, <c>IMonthlyReportFactsProvider</c>-in yazılı
    /// müqaviləsidir və pozulması SAKİT olardı: mağazası olmayan brend seçiləndə istifadəçi
    /// boş fayl gözləyərkən BÜTÜN şirkətin maaş/cərimə sətirlərini alardı. SQL tərəfdə bunu
    /// <c>= ANY('{}')</c> təmin edir; yaddaş tərəfi eyni davranmalıdır ki, iki tətbiq
    /// ayrılmasın.
    /// </summary>
    [Fact]
    public async Task Empty_StoreIds_Returns_Nothing_Not_Everything()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        provider.AddEmployee(TenantA, Guid.NewGuid(), "Aysel", "Aliyeva", StoreOne, "Mağaza 1");
        provider.AddEmployee(TenantA, Guid.NewGuid(), "Rəşad", "Bayramov", StoreTwo, "Mağaza 2");

        Assert.Empty(await provider.LoadAttendanceFactsAsync(ScopeA, April, Array.Empty<Guid>()));
        Assert.Empty(await provider.LoadSalesFactsAsync(ScopeA, April, Array.Empty<Guid>()));
        Assert.Empty(await provider.LoadFinesForRangeAsync(ScopeA, April, Array.Empty<Guid>()));
    }

    /// <summary>Mağazası olmayan işçi (sxemdə <c>employees.store_id</c> NULLABLE) süzgəc
    /// VERİLƏNDƏ düşür — SQL-dəki <c>e.store_id = ANY(@storeIds)</c> ilə eyni davranış.</summary>
    [Fact]
    public async Task Employee_Without_Store_Drops_When_Store_Filter_Given()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var homeless = Guid.NewGuid();
        provider.AddEmployee(TenantA, homeless, "Nigar", "Cəfərova", storeId: null, storeName: null, positionName: null);

        Assert.Empty(await provider.LoadAttendanceFactsAsync(ScopeA, April, new[] { StoreOne }));

        var unfiltered = Assert.Single(await provider.LoadAttendanceFactsAsync(ScopeA, April));
        // COALESCE(..., '—') qarşılığı — boş xana deyil, görünən tire.
        Assert.Equal("—", unfiltered.StoreName);
        Assert.Equal("—", unfiltered.PositionName);
    }

    // ─────────────── aralıq sərhədləri (HƏR İKİ UC DAXİLDİR) ───────────────

    [Fact]
    public async Task Attendance_Range_Includes_Both_Endpoints_And_Excludes_Neighbours()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var employee = Guid.NewGuid();
        provider.AddEmployee(TenantA, employee, "Aysel", "Aliyeva", StoreOne, "Mağaza 1");
        provider.AddAttendance(employee, new DateOnly(2026, 3, 31), verified: true);   // aralıqdan ƏVVƏL
        provider.AddAttendance(employee, new DateOnly(2026, 4, 1), verified: true);    // İLK gün
        provider.AddAttendance(employee, new DateOnly(2026, 4, 30), verified: true);   // SON gün
        provider.AddAttendance(employee, new DateOnly(2026, 5, 1), verified: true);    // aralıqdan SONRA

        var row = Assert.Single(await provider.LoadAttendanceFactsAsync(ScopeA, April));

        Assert.Equal(2, row.ActualWorkedDays);
    }

    [Fact]
    public async Task Single_Day_Range_Includes_That_Day()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var employee = Guid.NewGuid();
        var day = new DateOnly(2026, 4, 15);
        provider.AddEmployee(TenantA, employee, "Aysel", "Aliyeva", StoreOne, "Mağaza 1");
        provider.AddAttendance(employee, day, verified: true);

        var row = Assert.Single(await provider.LoadAttendanceFactsAsync(ScopeA, new ReportRange(day, day)));

        Assert.Equal(1, row.ActualWorkedDays);
    }

    [Fact]
    public async Task Sales_And_Points_Respect_Range_Endpoints()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var employee = Guid.NewGuid();
        provider.AddEmployee(TenantA, employee, "Aysel", "Aliyeva", StoreOne, "Mağaza 1");
        provider.AddSale(employee, new DateOnly(2026, 3, 31), 50m);
        provider.AddSale(employee, new DateOnly(2026, 4, 1), 10m);
        provider.AddSale(employee, new DateOnly(2026, 4, 30), 20m);
        provider.AddSale(employee, new DateOnly(2026, 5, 1), 70m);
        provider.AddPoints(employee, new DateOnly(2026, 4, 1), 5);
        provider.AddPoints(employee, new DateOnly(2026, 4, 30), 7);
        provider.AddPoints(employee, new DateOnly(2026, 5, 1), 100);

        var row = Assert.Single(await provider.LoadSalesFactsAsync(ScopeA, April));

        Assert.Equal(30m, row.GrossSales);
        Assert.Equal(12, row.EarnedPoints);
    }

    [Fact]
    public async Task Fines_Respect_Range_Endpoints()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var employee = Guid.NewGuid();
        provider.AddFine(AutoDelayFine(TenantA, employee, StoreOne, new DateTimeOffset(2026, 3, 31, 23, 0, 0, TimeSpan.Zero)));
        provider.AddFine(AutoDelayFine(TenantA, employee, StoreOne, new DateTimeOffset(2026, 4, 1, 0, 30, 0, TimeSpan.Zero)));
        provider.AddFine(AutoDelayFine(TenantA, employee, StoreOne, new DateTimeOffset(2026, 4, 30, 23, 30, 0, TimeSpan.Zero)));
        provider.AddFine(AutoDelayFine(TenantA, employee, StoreOne, new DateTimeOffset(2026, 5, 1, 1, 0, 0, TimeSpan.Zero)));

        var fines = await provider.LoadFinesForRangeAsync(ScopeA, April);

        Assert.Equal(2, fines.Count);
    }

    // ─────────────── sayğac tərifləri ───────────────

    [Fact]
    public async Task Norm_Days_And_Off_Days_Split_By_Shift_Plan()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var employee = Guid.NewGuid();
        provider.AddEmployee(TenantA, employee, "Aysel", "Aliyeva", StoreOne, "Mağaza 1", "Satıcı");
        provider.AddShiftAssignment(employee, new DateOnly(2026, 4, 1));
        provider.AddShiftAssignment(employee, new DateOnly(2026, 4, 2));
        provider.AddShiftAssignment(employee, new DateOnly(2026, 4, 3), isOffDay: true);

        var row = Assert.Single(await provider.LoadAttendanceFactsAsync(ScopeA, April));

        Assert.Equal(2, row.NormWorkDays);
        Assert.Equal(1, row.OffDays);
    }

    /// <summary>Planı olmayan işçi SƏTİRDƏN DÜŞMÜR — norması 0 çıxır və bu, HR üçün
    /// «bu işçiyə plan qurulmayıb» siqnalıdır (Python <c>report_repositories.py</c> başlığı).</summary>
    [Fact]
    public async Task Employee_Without_Plan_Still_Returns_Row_With_Zero_Norm()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var employee = Guid.NewGuid();
        provider.AddEmployee(TenantA, employee, "Aysel", "Aliyeva", StoreOne, "Mağaza 1", "Satıcı");
        provider.AddAttendance(employee, new DateOnly(2026, 4, 10), verified: true);

        var row = Assert.Single(await provider.LoadAttendanceFactsAsync(ScopeA, April));

        Assert.Equal(0, row.NormWorkDays);
        Assert.Equal(1, row.ActualWorkedDays);
    }

    [Fact]
    public async Task Only_Verified_Check_Ins_Count_As_Worked_Days()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var employee = Guid.NewGuid();
        provider.AddEmployee(TenantA, employee, "Aysel", "Aliyeva", StoreOne, "Mağaza 1");
        provider.AddAttendance(employee, new DateOnly(2026, 4, 10), verified: true);
        provider.AddAttendance(employee, new DateOnly(2026, 4, 11), verified: false);
        provider.AddAttendance(employee, new DateOnly(2026, 4, 12), verified: false, unauthorizedAbsence: true);

        var row = Assert.Single(await provider.LoadAttendanceFactsAsync(ScopeA, April));

        Assert.Equal(1, row.ActualWorkedDays);
        Assert.Equal(1, row.UnauthorizedAbsences);
    }

    /// <summary><c>REVERSED</c>/<c>CORRECTED</c> xal premiyaya getmir —
    /// SQL-dəki <c>pl.status = 'ACTIVE'</c> şərti.</summary>
    [Fact]
    public async Task Non_Active_Points_Are_Excluded()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var employee = Guid.NewGuid();
        provider.AddEmployee(TenantA, employee, "Aysel", "Aliyeva", StoreOne, "Mağaza 1");
        provider.AddPoints(employee, new DateOnly(2026, 4, 10), 10);
        provider.AddPoints(employee, new DateOnly(2026, 4, 11), 40, isActive: false);

        var row = Assert.Single(await provider.LoadSalesFactsAsync(ScopeA, April));

        Assert.Equal(10, row.EarnedPoints);
    }

    /// <summary>Cərimə siyahısı SÜZÜLMÜR: artıq ixrac olunmuş sətir də qayıdır ki,
    /// use case onu sayıb «təkrar tutulmur» xəbərdarlığına çevirə bilsin.</summary>
    [Fact]
    public async Task Already_Exported_Fine_Is_Still_Returned()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var employee = Guid.NewGuid();
        // `MarkExported` DEYİL, `Reconstitute`: artıq ixrac olunmuş sətir bazadan MƏHZ belə
        // oxunur və `MarkExported` eyni obyekti ikinci dəfə işarələməyi qadağan edir
        // (`IsExportable` false). Test DB oxu yolunu təqlid edir, domen keçidini yox.
        var fine = Fine.Reconstitute(
            id: Guid.NewGuid(), tenantId: TenantA, employeeId: employee, storeId: StoreOne,
            source: FineSource.AutoDelay, amount: new Money(10m),
            issuedAt: new DateTimeOffset(2026, 4, 8, 12, 0, 0, TimeSpan.Zero),
            fineTypeId: null, leaveRequestId: Guid.NewGuid(), issuedBy: null,
            photoEvidenceUrl: null, idempotencyKey: null,
            status: FineStatus.Published,
            publishedAt: new DateTimeOffset(2026, 4, 8, 13, 0, 0, TimeSpan.Zero),
            reviewedBy: null, reviewDecisionReason: null,
            appealWindowClosesAt: new DateTimeOffset(2026, 4, 11, 13, 0, 0, TimeSpan.Zero),
            reversedBy: null, reversedAt: null, reversalReason: null,
            exportedPeriod: "2026-03", reviewBatchId: null, hasOpenAppeal: false);
        provider.AddFine(fine);

        var fines = await provider.LoadFinesForRangeAsync(ScopeA, April);

        Assert.Equal("2026-03", Assert.Single(fines).ExportedPeriod);
    }

    // ─────────────── «Qeyd» mətni ───────────────

    [Fact]
    public async Task Multiple_Corrections_Join_With_Pipe_In_Correction_Order()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var employee = Guid.NewGuid();
        provider.AddExportCorrection(TenantA, employee, new DateOnly(2026, 4, 3), "FAKTIKI_GUN", "20", "21",
            new DateTimeOffset(2026, 4, 25, 9, 0, 0, TimeSpan.Zero));
        provider.AddExportCorrection(TenantA, employee, new DateOnly(2026, 4, 4), "QEYD", null, "Xəstəlik vərəqəsi",
            new DateTimeOffset(2026, 4, 25, 10, 0, 0, TimeSpan.Zero));

        var notes = await provider.LoadExportNotesAsync(ScopeA, April);

        Assert.Equal("Faktiki işlənilən gün: 20 → 21 | Xəstəlik vərəqəsi", notes[employee]);
    }

    [Fact]
    public async Task Corrections_Outside_Range_Are_Ignored()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var employee = Guid.NewGuid();
        provider.AddExportCorrection(TenantA, employee, new DateOnly(2026, 5, 1), "QEYD", null, "May qeydi",
            new DateTimeOffset(2026, 5, 2, 9, 0, 0, TimeSpan.Zero));

        Assert.Empty(await provider.LoadExportNotesAsync(ScopeA, April));
    }

    // ─────────────── Root scope QADAĞASI ───────────────

    [Fact]
    public async Task Root_Scope_Is_Rejected_By_Every_Method()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();

        await Assert.ThrowsAsync<ArgumentException>(
            () => provider.LoadAttendanceFactsAsync(TenantScope.Root, April));
        await Assert.ThrowsAsync<ArgumentException>(
            () => provider.LoadSalesFactsAsync(TenantScope.Root, April));
        await Assert.ThrowsAsync<ArgumentException>(
            () => provider.LoadFinesForRangeAsync(TenantScope.Root, April));
        await Assert.ThrowsAsync<ArgumentException>(
            () => provider.LoadExportNotesAsync(TenantScope.Root, April));
    }

    /// <summary>Rədd SÜKUTLA boş siyahı deyil — mesaj səbəbi adlandırır ki, «hesabat boş
    /// çıxdı» səhvi «Root ilə çağırdın» səbəbini gizlətməsin.</summary>
    [Fact]
    public async Task Root_Rejection_Message_Names_The_Reason()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        // Root sətir gizlətməsin deyə əvvəlcə hər iki tenant-in datası əlavə olunur:
        // «boş olduğu üçün boş qayıtdı» ilə «qadağan olduğu üçün atıldı» qarışmasın.
        provider.AddEmployee(TenantA, Guid.NewGuid(), "Aysel", "Aliyeva", StoreOne, "Mağaza 1");
        provider.AddEmployee(TenantB, Guid.NewGuid(), "Rəşad", "Bayramov", StoreTwo, "Mağaza 2");

        var ex = await Assert.ThrowsAsync<ArgumentException>(
            () => provider.LoadAttendanceFactsAsync(TenantScope.Root, April));

        Assert.Contains("Root", ex.Message, StringComparison.Ordinal);
        Assert.Equal("tenantScope", ex.ParamName);
    }

    // ─────────────── sıralama ───────────────

    /// <summary>SQL <c>ORDER BY s.name NULLS LAST, e.last_name, e.first_name</c> —
    /// offline və onlayn çıxarılmış Excel sətir-sətir tutuşdurula bilməlidir.</summary>
    [Fact]
    public async Task Rows_Are_Ordered_By_Store_Then_Last_Then_First_Name()
    {
        var provider = new InMemoryMonthlyReportFactsProvider();
        var noStore = Guid.NewGuid();
        var storeBZamanov = Guid.NewGuid();
        var storeAYusifov = Guid.NewGuid();
        var storeAAliyev = Guid.NewGuid();
        provider.AddEmployee(TenantA, noStore, "Nigar", "Cəfərova", storeId: null, storeName: null);
        provider.AddEmployee(TenantA, storeBZamanov, "Elvin", "Zamanov", StoreTwo, "B Mağaza");
        provider.AddEmployee(TenantA, storeAYusifov, "Kamran", "Yusifov", StoreOne, "A Mağaza");
        provider.AddEmployee(TenantA, storeAAliyev, "Aysel", "Aliyeva", StoreOne, "A Mağaza");

        var facts = await provider.LoadAttendanceFactsAsync(ScopeA, April);

        Assert.Equal(
            new[] { storeAAliyev, storeAYusifov, storeBZamanov, noStore },
            facts.Select(f => f.EmployeeId).ToArray());
    }

    // ─────────────── köməkçilər ───────────────

    /// <summary><c>AUTO_DELAY</c> cəriməsi — <c>Issue</c> bu mənbə üçün
    /// <c>leaveRequestId</c> tələb edir (audit: «bu pul haradan kəsildi?»).</summary>
    private static Fine AutoDelayFine(Guid tenantId, Guid employeeId, Guid storeId, DateTimeOffset issuedAt) =>
        Fine.Issue(
            fineId: Guid.NewGuid(),
            tenantId: tenantId,
            employeeId: employeeId,
            storeId: storeId,
            source: FineSource.AutoDelay,
            amount: new Money(10m),
            issuedAt: issuedAt,
            leaveRequestId: Guid.NewGuid());
}
