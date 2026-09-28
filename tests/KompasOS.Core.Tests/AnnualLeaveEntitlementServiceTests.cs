using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.AnnualLeave;
using KompasOS.Core.Domain.AnnualLeave;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using Xunit;

// `TenantScope.ForTests` qəsdən [Obsolete]-dir ki, məhsul kodunda istifadə edilməsin —
// testdə isə məhz o nəzərdə tutulub. Bütün digər test faylları eyni pragma ilə susdurur;
// bu fayl unudulmuşdu və CI-nin `/warnaserror` qapısını CS0618 ilə sındırırdı.
#pragma warning disable CS0618

namespace KompasOS.Core.Tests;

/// <summary>
/// FAZA 6 / Y-28 — doqquz <c>ANNUAL_LEAVE_*</c> Root parametrinin ƏSLİNDƏ oxunduğunu sübut edir.
/// <para>
/// Bu testlərin əsas dəyəri budur: əvvəl parametrləri Root panelində dəyişmək HEÇ NƏYƏ
/// təsir etmirdi. Hər test bir parametri defoltdan fərqli qoyur və nəticənin DƏYİŞDİYİNİ
/// yoxlayır — yəni dəyər həqiqətən oxunub hesablamaya girir.
/// </para>
/// </summary>
public class AnnualLeaveEntitlementServiceTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-1111-1111-1111-000000000028");
    private static readonly Guid Emp = new("bbbbbbbb-1111-1111-1111-000000000028");
    private static readonly TenantScope Scope = TenantScope.ForTests(Tenant);
    private static readonly DateOnly Hire = new(2015, 6, 1);

    private static (AnnualLeaveEntitlementService Service, BalanceRepo Repo) Make(
        DateOnly? hireDate = null,
        params (SystemLimitKey Key, string Value)[] overrides)
    {
        var repo = new BalanceRepo();
        var employees = new TestAnnualLeave.StubEmployees();
        employees.Add(Tenant, Emp, hireDate ?? Hire);
        var limits = overrides.Length == 0
            ? TestAnnualLeave.DefaultLimits()
            : new TestAnnualLeave.OverrideLimits(overrides);
        return (TestAnnualLeave.Service(repo, limits, employees), repo);
    }

    // ─────────────── parametrlərin oxunması ───────────────

    [Fact]
    public async Task Base_entitlement_and_seniority_come_from_root_parameters()
    {
        // Defolt: 21 baza + (2015→2026 = 11 il / 5 = 2 dövr) × 1 gün = 23.
        var (svc, _) = Make();
        var e = await svc.ComputeAsync(Scope, Tenant, Emp, 2026, new DateOnly(2026, 12, 31));

        Assert.Equal(23m, e.EntitledDays);
        Assert.Equal(Hire, e.HireDate);
    }

    [Fact]
    public async Task Changing_the_base_days_parameter_changes_the_entitlement()
    {
        var (svc, _) = Make(null, (SystemLimitKey.AnnualLeaveBaseEntitlementDays, "30.00"));
        var e = await svc.ComputeAsync(Scope, Tenant, Emp, 2026, new DateOnly(2026, 12, 31));

        Assert.Equal(32m, e.EntitledDays);   // 30 + 2 dövr
    }

    [Fact]
    public async Task Changing_the_seniority_bonus_changes_the_entitlement()
    {
        var (svc, _) = Make(null,
            (SystemLimitKey.AnnualLeaveSeniorityPeriodYears, "2"),
            (SystemLimitKey.AnnualLeaveSeniorityBonusDays, "3.00"),
            (SystemLimitKey.AnnualLeaveSeniorityBonusMaxDays, "9.00"));

        var e = await svc.ComputeAsync(Scope, Tenant, Emp, 2026, new DateOnly(2026, 12, 31));

        // 11 il / 2 = 5 dövr × 3 = 15 gün, tavan 9 → 21 + 9.
        Assert.Equal(30m, e.EntitledDays);
    }

    [Fact]
    public async Task Accrual_period_parameter_drives_the_accrued_days()
    {
        var (svc, _) = Make(null, (SystemLimitKey.AnnualLeaveAccrualPeriod, "MONTHLY"));
        var e = await svc.ComputeAsync(Scope, Tenant, Emp, 2026, new DateOnly(2026, 3, 15));

        // 23 hüquq / 12 ay = 1.92 (yuvarlaqlaşdırılmış) × 3 tamamlanmış ay.
        Assert.Equal(AccrualPeriod.Monthly, e.AccrualPeriod);
        Assert.Equal(5.76m, e.AccruedDays);
        Assert.Equal(23m, e.EntitledDays);
    }

    /// <summary>İllik ritmdə haqq ilin əvvəlində TAM verilir — accrual bölünmür.</summary>
    [Fact]
    public async Task Annual_period_grants_everything_immediately()
    {
        var (svc, _) = Make();
        var e = await svc.ComputeAsync(Scope, Tenant, Emp, 2026, new DateOnly(2026, 1, 2));

        Assert.Equal(23m, e.AccruedDays);
    }

    [Fact]
    public async Task Carryover_deadline_parameters_are_read()
    {
        var (svc, _) = Make(null,
            (SystemLimitKey.AnnualLeaveCarryoverDeadlineMonth, "6"),
            (SystemLimitKey.AnnualLeaveCarryoverDeadlineDay, "15"));

        var e = await svc.ComputeAsync(Scope, Tenant, Emp, 2026, new DateOnly(2026, 6, 1));

        Assert.Equal(new DateOnly(2026, 6, 15), e.CarryoverDeadline);
        Assert.True(e.CarryoverStillUsable);
    }

    [Fact]
    public async Task Carried_over_days_expire_after_the_deadline()
    {
        var (svc, repo) = Make();   // defolt son tarix 31 mart
        repo.Set(new AnnualLeaveBalance(Tenant, Emp, 2026, 23m, CarriedOverDays: 5m, UsedDays: 0m));

        var before = await svc.ComputeAsync(Scope, Tenant, Emp, 2026, new DateOnly(2026, 3, 31));
        var after = await svc.ComputeAsync(Scope, Tenant, Emp, 2026, new DateOnly(2026, 4, 1));

        Assert.Equal(28m, before.AvailableNowDays);   // 23 qazanılmış + 5 köçürülmüş
        Assert.Equal(23m, after.AvailableNowDays);    // köçürülmüş 5 gün YANDI
        Assert.Equal(28m, after.RemainingDays);       // ilin ümumi qalığı isə dəyişmir
    }

    // ─────────────── köçürmə ───────────────

    [Fact]
    public async Task Carry_over_is_capped_by_the_root_parameter()
    {
        var (svc, repo) = Make(null, (SystemLimitKey.AnnualLeaveCarryoverMaxDays, "3.00"));
        repo.Set(new AnnualLeaveBalance(Tenant, Emp, 2026, 21m, 0m, UsedDays: 11m));  // 10 qalıq

        var carried = await svc.ComputeCarryOverAsync(Scope, Tenant, Emp, 2026);

        Assert.Equal(3m, carried);
    }

    /// <summary>Balans sətri yoxdursa köçürüləsi qalıq da yoxdur — 0, exception deyil.</summary>
    [Fact]
    public async Task Carry_over_without_a_balance_row_is_zero()
    {
        var (svc, _) = Make();
        Assert.Equal(0m, await svc.ComputeCarryOverAsync(Scope, Tenant, Emp, 2026));
    }

    // ─────────────── balans provisioning-i ───────────────

    /// <summary>
    /// Balans sətri AÇILIR: haqq + əvvəlki ildən köçürmə. Əvvəl köçürmə hesablanırdı,
    /// lakin nəticəni HEÇ KİM yazmırdı — il dönümündə günlər keçmirdi.
    /// </summary>
    [Fact]
    public async Task Provisioning_opens_the_row_with_entitlement_plus_carry_over()
    {
        var (svc, repo) = Make();
        // 2025-in qalığı: 23 haqq − 18 istifadə = 5, tavan 5 → 5 köçür.
        repo.Set(new AnnualLeaveBalance(Tenant, Emp, 2025, 23m, 0m, UsedDays: 18m));

        var r = await svc.ProvisionYearAsync(Scope, Tenant, Emp, 2026, Hire);

        Assert.True(r.Created);
        Assert.Equal(23m, r.EntitledDays);
        Assert.Equal(5m, r.CarriedOverDays);
        Assert.Equal((Tenant, Emp, 2026, 23m, 5m), repo.LastProvisioned);
    }

    /// <summary>
    /// Mövcud sətrin ÜSTÜNƏ yazılmır — təkrar icra köçürməni iki dəfə əlavə etməməli,
    /// HR-in əl ilə düzəlişini silməməlidir.
    /// </summary>
    [Fact]
    public async Task Provisioning_twice_does_not_double_the_carry_over()
    {
        var (svc, repo) = Make();
        repo.Set(new AnnualLeaveBalance(Tenant, Emp, 2025, 23m, 0m, UsedDays: 18m));

        var first = await svc.ProvisionYearAsync(Scope, Tenant, Emp, 2026, Hire);
        repo.AlreadyExists = true;                     // birinci icra sətri açdı
        var second = await svc.ProvisionYearAsync(Scope, Tenant, Emp, 2026, Hire);

        Assert.True(first.Created);
        Assert.False(second.Created);                  // toxunulmadı
        Assert.Equal(1, repo.ProvisionAttempts - 1);   // ikinci cəhd DO NOTHING-ə düşdü
    }

    /// <summary>
    /// TAPINTI #10 — <b>il ortasında işə düşən işçi haqqı PROPORSİONAL alır.</b>
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> baza haqq heç vaxt bölünmürdü — 1 iyunda işə düşən işçi 21
    /// günlük TAM haqq alırdı, 15 dekabrda işə düşən də. SPEC isə açıq deyir:
    /// «ANNUAL = ilin əvvəlində tam verilir (işə yeni düşəndə İŞƏ QƏBUL TARİXİNƏ GÖRƏ
    /// PROPORSİONAL)». Rəqəm bir dəfə balansa yazıldığı üçün səhv növbəti illərə də
    /// köçürmə vasitəsilə keçirdi. Bu testin ÖZÜ həmin səhvi kilidləyirdi
    /// (<c>Assert.Equal(21m, …)</c>).
    /// </para>
    /// <para>
    /// 1 iyun – 31 dekabr 2026 = 214 gün / 365 → 21 × 214 / 365 = 12.31 gün.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_mid_year_hire_gets_a_prorated_entitlement_and_no_carry_over()
    {
        var (svc, repo) = Make();   // 2025 üçün sətir QOYULMUR

        var r = await svc.ProvisionYearAsync(Scope, Tenant, Emp, 2026, new DateOnly(2026, 6, 1));

        Assert.Equal(0m, r.CarriedOverDays);
        Assert.Equal(12.31m, r.EntitledDays);
    }

    /// <summary>İlin ƏVVƏLİNDƏN işləyən (və ya köhnə) işçi TAM haqq alır — bölgü yalnız işə qəbul ilinə aiddir.</summary>
    [Fact]
    public async Task An_employee_hired_in_an_earlier_year_still_gets_the_full_entitlement()
    {
        var (svc, _) = Make();

        var r = await svc.ProvisionYearAsync(Scope, Tenant, Emp, 2026, new DateOnly(2024, 3, 15));

        Assert.Equal(21m, r.EntitledDays);
    }

    /// <summary>1 yanvarda işə düşən il boyu işləyir — bölgü onu azaltmır.</summary>
    [Fact]
    public async Task A_hire_on_january_first_is_not_reduced_by_proration()
    {
        var (svc, _) = Make();

        var r = await svc.ProvisionYearAsync(Scope, Tenant, Emp, 2026, new DateOnly(2026, 1, 1));

        Assert.Equal(21m, r.EntitledDays);
    }

    /// <summary>
    /// İşə qəbul tarixi NAMƏLUMdursa bölgü tətbiq OLUNMUR — «bu gün işə düşüb» fərziyyəsi
    /// işçiyə cəmi bir neçə gün haqq yazardı.
    /// </summary>
    [Fact]
    public async Task An_unknown_hire_date_keeps_the_full_base_entitlement()
    {
        var (svc, _) = Make();

        var r = await svc.ProvisionYearAsync(Scope, Tenant, Emp, 2026, hireDate: null);

        Assert.Equal(21m, r.EntitledDays);
    }

    // ─────────────── #7 / #9: «istifadə et ya itir» ───────────────

    /// <summary>
    /// TAPINTI #7 — <b>yanmış köçürmə növbəti ilə YENİDƏN köçürülürdü.</b>
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <c>ComputeCarryOverAsync</c> bazanı <c>RemainingDays</c>-dən
    /// (<c>entitled + carried − used</c>) götürürdü. Yəni əvvəlki ildən gələn köçürmə
    /// növbəti ilə də köçürülürdü və «istifadə et ya itir» qaydası heç vaxt işləmirdi —
    /// balans ildən-ilə şişirdi. İndi baza yalnız HƏMİN İLİN öz qalığıdır (FIFO: köçürmə
    /// əvvəl xərclənir).
    /// </para>
    /// </summary>
    [Theory]
    // entitled, carried, used  →  gözlənilən köçürmə (tavan 5)
    [InlineData(21, 0, 0, 5)]     // heç nə istifadə olunmayıb → tavan qədər
    [InlineData(21, 5, 0, 5)]     // köçürmə istifadə edilməyib — TƏKRAR köçürülmür
    [InlineData(21, 5, 5, 5)]     // yalnız köçürmə xərclənib → öz haqqı toxunulmaz
    [InlineData(21, 5, 24, 2)]    // 5 köçürmə + 19 öz haqqı → 2 gün qalıb
    [InlineData(21, 5, 26, 0)]    // hamısı xərclənib
    public void Carry_over_is_computed_from_this_years_own_remainder(
        int entitled, int carried, int used, int expected)
    {
        var remaining = AnnualLeavePolicy.OwnYearRemaining(entitled, carried, used);
        Assert.Equal(expected, AnnualLeavePolicy.CarryOver(remaining, maxCarryDays: 5m));
    }

    /// <summary>
    /// TAPINTI #9 — son tarix keçməmişdən ƏVVƏL köçürmə yandırılmır, sonra yandırılır.
    /// <para>
    /// SPEC <c>expire_carryover</c> əməliyyatı C#-da ümumiyyətlə yox idi: son tarix yalnız
    /// GÖSTƏRİM üçün hesablanırdı və heç bir günü silmirdi.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Carryover_is_only_expired_after_the_deadline()
    {
        var (svc, repo) = Make();

        // Defolt son tarix: 31 mart (DefaultLimits).
        Assert.Equal(0, await svc.ExpireCarryoverAsync(Scope, Tenant, 2026, new DateOnly(2026, 3, 31)));
        Assert.Equal(0, repo.ExpireCalls);

        Assert.Equal(0, await svc.ExpireCarryoverAsync(Scope, Tenant, 2026, new DateOnly(2026, 4, 1)));
        Assert.Equal(1, repo.ExpireCalls);
    }

    // ─────────────── gün sayma rejimi ───────────────

    /// <summary>1–10 iyul 2026: 8 iş günü (4–5 və 11 həftəsonu), 10 təqvim günü.</summary>
    [Fact]
    public async Task Day_count_mode_parameter_switches_working_and_calendar_days()
    {
        var start = new DateOnly(2026, 7, 1);
        var end = new DateOnly(2026, 7, 10);

        var (working, _) = Make();
        var (calendar, _) = Make(null, (SystemLimitKey.AnnualLeaveDayCountMode, "CALENDAR_DAYS"));

        Assert.Equal(8m, await working.CountDeductibleDaysAsync(Scope, Emp, start, end));
        Assert.Equal(10m, await calendar.CountDeductibleDaysAsync(Scope, Emp, start, end));
    }

    /// <summary>
    /// Canlı QA (2026-09-28): bir işçinin iki gözləyən sorğusu (1 gün və 2 gün) HR ekranında
    /// ikisi də «2 gün» görünürdü — toplu nəticə işçi ID-si ilə açarlanırdı. Hər aralıq öz sayını alır.
    /// </summary>
    [Fact]
    public async Task Each_request_of_the_same_employee_gets_its_own_day_count()
    {
        var (calendar, _) = Make(null, (SystemLimitKey.AnnualLeaveDayCountMode, "CALENDAR_DAYS"));
        var oneDay = (Emp, new DateOnly(2026, 9, 28), new DateOnly(2026, 9, 28));
        var twoDays = (Emp, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 3));

        var counts = await calendar.CountDeductibleDaysBatchAsync(Scope, new[] { oneDay, twoDays });

        Assert.Equal(1m, counts[oneDay]);
        Assert.Equal(2m, counts[twoDays]);
    }

    [Fact]
    public async Task Unknown_day_count_mode_is_rejected_loudly()
    {
        var (svc, _) = Make(null, (SystemLimitKey.AnnualLeaveDayCountMode, "BUSINESS_HOURS"));

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            svc.CountDeductibleDaysAsync(Scope, Emp, new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 10)));
    }

    // ─────────────── fail-closed ───────────────

    /// <summary>
    /// Tapılmayan işçi üçün «baza haqq» qaytarmaq stajlı işçiyə AZ gün verərdi və heç kim
    /// səhvi görməzdi — ona görə səssiz nəticə əvəzinə exception.
    /// </summary>
    [Fact]
    public async Task Unknown_employee_throws_instead_of_returning_a_plausible_number()
    {
        var (svc, _) = Make();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.ComputeAsync(Scope, Tenant, Guid.NewGuid(), 2026, new DateOnly(2026, 6, 1)));
    }

    /// <summary>İşə qəbul tarixi bilinmirsə staj UYDURULMUR — yalnız baza haqq.</summary>
    [Fact]
    public async Task Missing_hire_date_yields_the_base_entitlement_only()
    {
        var repo = new BalanceRepo();
        var employees = new TestAnnualLeave.StubEmployees();
        employees.Add(Tenant, Emp, hireDate: null);
        var svc2 = TestAnnualLeave.Service(repo, TestAnnualLeave.DefaultLimits(), employees);

        var e = await svc2.ComputeAsync(Scope, Tenant, Emp, 2026, new DateOnly(2026, 12, 31));

        Assert.Null(e.HireDate);
        Assert.Equal(21m, e.EntitledDays);
    }

    /// <summary>
    /// Baza haqq 0 yazılıbsa bu «limitsiz» sentineli DEYİL — «illik məzuniyyət hüququ yoxdur»
    /// real siyasət deyil, dəyər sadəcə yazılmayıb. Fallback defolta düşür.
    /// </summary>
    [Fact]
    public async Task Zero_base_days_falls_back_to_the_default_not_to_zero_entitlement()
    {
        var (svc, _) = Make(null, (SystemLimitKey.AnnualLeaveBaseEntitlementDays, "0.00"));
        var e = await svc.ComputeAsync(Scope, Tenant, Emp, 2026, new DateOnly(2026, 12, 31));

        Assert.Equal(23m, e.EntitledDays);
    }

    // ─────────────── qoşqu ───────────────

    private sealed class BalanceRepo : IAnnualLeaveRepository
    {
        /// <summary>Köçürmə yandırma neçə dəfə REAL çağırılıb — son tarix qapısını sübut edir.</summary>
        public int ExpireCalls { get; private set; }

        public Task<int> ExpireCarryoverAsync(Guid tenantId, int year, CancellationToken ct = default)
        {
            ExpireCalls++;
            return Task.FromResult(0);
        }

        private readonly ConcurrentDictionary<int, AnnualLeaveBalance> _balances = new();

        public void Set(AnnualLeaveBalance b) => _balances[b.Year] = b;

        public Task<AnnualLeaveBalance?> GetBalanceAsync(Guid t, Guid e, int year, CancellationToken ct = default)
            => Task.FromResult(_balances.TryGetValue(year, out var b) ? b : null);

        public bool AlreadyExists { get; set; }
        public int ProvisionAttempts { get; private set; }
        public (Guid, Guid, int, decimal, decimal)? LastProvisioned { get; private set; }

        public Task<bool> ProvisionBalanceAsync(
            Guid t, Guid e, int year, decimal entitled, decimal carried, CancellationToken ct = default)
        {
            ProvisionAttempts++;
            if (AlreadyExists) return Task.FromResult(false);   // ON CONFLICT DO NOTHING
            LastProvisioned = (t, e, year, entitled, carried);
            return Task.FromResult(true);
        }

        public Task<AnnualLeaveRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult<AnnualLeaveRequest?>(null);
        public Task<AnnualLeaveRequest?> FindOverlappingApprovedAsync(
            Guid t, Guid e, DateOnly s, DateOnly en, CancellationToken ct = default)
            => Task.FromResult<AnnualLeaveRequest?>(null);
        public Task SaveAsync(AnnualLeaveRequest r, CancellationToken ct = default) => Task.CompletedTask;
        // Bu qoşqu sorğu SAXLAMIR — qərar yolu bu testlərdə sınanmır.
        public Task<bool> TryMarkDecidedAsync(
            Guid t, AnnualLeaveRequest r, AnnualLeaveStatus expected, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task<bool> ConsumeBalanceAsync(Guid t, Guid e, int y, decimal d, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task RestoreBalanceAsync(Guid t, Guid e, int y, decimal d, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
