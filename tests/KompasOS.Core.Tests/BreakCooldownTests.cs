using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Leaves;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// FASİLƏLƏR ARASI SOYUMA MÜDDƏTİ (<c>BREAK_COOLDOWN_MINUTES</c>).
///
/// <para>
/// <b>Nə çatmırdı:</b> gündəlik fasilə sayı (<c>LUNCH_BREAK_DAILY_COUNT</c> /
/// <c>TEA_BREAK_DAILY_COUNT</c>) və aylıq dəqiqə həddi mövcud idi, LAKİN hər ikisi SPEC-ə
/// görə yalnız XƏBƏRDARLIQ edir — heç nəyi bloklamır. Nəticədə işçi qayıdan kimi yenidən
/// «İcazə istəyirəm» basa bilirdi: gün ərzində 20 dəfə 3 dəqiqəlik çıxış heç bir həddə
/// dəymirdi, çünki nə say bloklayırdı, nə də iki çıxış arasında minimum ara vardı.
/// </para>
///
/// <para>
/// <b>Niyə bu hədd BLOKLAYIR, digərləri yox:</b> gündəlik say və aylıq dəqiqə keçmişə
/// baxan MÜHASİBAT hədləridir — aşılması işi dayandırmamalıdır (SPEC 10843 / 10908 / 11530).
/// Soyuma müddəti isə davranış qapısıdır: bloklamasa TAMAMİLƏ mənasızdır, çünki onun
/// yeganə işi növbəti çıxışı gecikdirməkdir.
/// </para>
///
/// <para>
/// <b>0 = söndürülü</b> — mövcud quraşdırmalarda davranış dəyişmir və parametri təyin
/// etməmiş tenant bloklanmır (eyni qayda <see cref="LeaveQuotaPolicy.IsDailyBreakLimitReached"/>-də də var).
/// </para>
/// </summary>
public class BreakCooldownTests
{
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-1111-0000-0000-000000000001");
    private static readonly Guid Employee = Guid.Parse("bbbbbbbb-1111-0000-0000-000000000002");
    private static readonly Guid Store = Guid.Parse("cccccccc-1111-0000-0000-000000000003");
    private static readonly DateTimeOffset Now = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    // ─────────────── saf siyasət ───────────────

    /// <summary>Hədd təyin edilməyibsə (0) soyuma YOXDUR — susdurulmuş parametr bloklamır.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_zero_or_negative_cooldown_never_blocks(int cooldown)
        => Assert.Equal(0, LeaveQuotaPolicy.CooldownRemainingMinutes(
            cooldown, Now.AddMinutes(-1), Now));

    /// <summary>İşçinin heç bir bağlanmış icazəsi yoxdursa soyuma tətbiq olunmur.</summary>
    [Fact]
    public void The_first_leave_of_the_employee_is_never_on_cooldown()
        => Assert.Equal(0, LeaveQuotaPolicy.CooldownRemainingMinutes(30, null, Now));

    /// <summary>Soyuma dolubsa qalıq 0-dır — sərhəd DAXİLDİR (tam 30 dəqiqə keçib).</summary>
    [Fact]
    public void Exactly_at_the_boundary_the_cooldown_is_over()
        => Assert.Equal(0, LeaveQuotaPolicy.CooldownRemainingMinutes(
            30, Now.AddMinutes(-30), Now));

    /// <summary>
    /// Qalıq YUXARI yuvarlaqlaşır: 29 dəq 1 san keçəndə «0 dəqiqə qalıb» yazıb yenə də
    /// bloklamaq istifadəçini çaşdırardı.
    /// </summary>
    [Fact]
    public void The_remaining_minutes_round_up_so_the_message_never_says_zero_while_blocking()
    {
        var remaining = LeaveQuotaPolicy.CooldownRemainingMinutes(
            30, Now.AddMinutes(-29).AddSeconds(-1), Now);

        Assert.Equal(1, remaining);
    }

    /// <summary>
    /// Sonuncu qayıdış GƏLƏCƏKDƏ görünürsə (əl ilə vaxt düzəlişi, saat sürüşməsi) tam
    /// soyuma tətbiq olunur. Keçən vaxtı mənfi saymaq soyumanı sıfırlayardı — yəni
    /// vaxtı irəli yazmaq qapını açardı.
    /// </summary>
    [Fact]
    public void A_return_stamped_in_the_future_does_not_shorten_the_cooldown()
        => Assert.Equal(30, LeaveQuotaPolicy.CooldownRemainingMinutes(
            30, Now.AddMinutes(10), Now));

    // ─────────────── use case qapısı ───────────────

    /// <summary>
    /// Soyuma müddəti bitməyibsə icazə AÇILMIR və səbəb qalıq dəqiqə ilə qaytarılır.
    /// </summary>
    [Fact]
    public async Task A_second_leave_inside_the_cooldown_window_is_refused()
    {
        var quotas = new TestLeaveQuotas { LastLeaveEnd = Now.AddMinutes(-4) };
        var repo = new Repo();
        var uc = Make(quotas, new CooldownLimits(any: 10), repo);

        var result = await uc.OpenLeaveAsync(
            Tenant, Employee, Store, employeeIsInStore: true,
            leaveTypeId: StubLeaveTypeCatalog.OfMinutes(15));

        Assert.Equal(LeaveVerificationOutcome.CooldownActive, result.Outcome);
        Assert.Equal(6, result.CooldownRemainingMinutes);
        Assert.Null(result.Request);
        // Sətir YARADILMIR və sayğac ARTMIR — rədd edilən çıxış istifadə sayılmamalıdır.
        Assert.Empty(repo.Saved);
        Assert.Empty(quotas.Recorded);
    }

    /// <summary>Soyuma dolandan sonra eyni işçi normal qaydada çıxa bilir.</summary>
    [Fact]
    public async Task Once_the_cooldown_has_elapsed_the_leave_opens_normally()
    {
        var quotas = new TestLeaveQuotas { LastLeaveEnd = Now.AddMinutes(-11) };
        var uc = Make(quotas, new CooldownLimits(any: 10));

        var result = await uc.OpenLeaveAsync(
            Tenant, Employee, Store, employeeIsInStore: true,
            leaveTypeId: StubLeaveTypeCatalog.OfMinutes(15));

        Assert.Equal(LeaveVerificationOutcome.Ok, result.Outcome);
        Assert.Equal(0, result.CooldownRemainingMinutes);
    }

    /// <summary>
    /// Parametr 0 olanda qapı TAMAMİLƏ yoxdur — mövcud müştərilərin davranışı dəyişmir.
    /// </summary>
    [Fact]
    public async Task With_the_parameter_switched_off_back_to_back_leaves_still_work()
    {
        var quotas = new TestLeaveQuotas { LastLeaveEnd = Now.AddSeconds(-30) };
        var uc = Make(quotas, new CooldownLimits(any: 0));

        var result = await uc.OpenLeaveAsync(
            Tenant, Employee, Store, employeeIsInStore: true,
            leaveTypeId: StubLeaveTypeCatalog.OfMinutes(15));

        Assert.Equal(LeaveVerificationOutcome.Ok, result.Outcome);
    }

    /// <summary>
    /// Sonuncu qayıdış OXUNA BİLMƏSƏ icazə açılmır (<c>QuotaUnavailable</c>) — digər kvota
    /// faktları ilə eyni fail-closed qayda. Əks halda şəbəkə kəsintisi soyumanı söndürərdi.
    /// </summary>
    [Fact]
    public async Task When_the_last_return_cannot_be_read_the_leave_is_refused()
    {
        var uc = Make(new CooldownReadFails(), new CooldownLimits(any: 10));

        var result = await uc.OpenLeaveAsync(
            Tenant, Employee, Store, employeeIsInStore: true,
            leaveTypeId: StubLeaveTypeCatalog.OfMinutes(15));

        Assert.Equal(LeaveVerificationOutcome.QuotaUnavailable, result.Outcome);
    }

    /// <summary>
    /// <b>Qapı domendədir, ekranda deyil.</b> Kiosk ekranı da, proqramın içindəki işçi
    /// ekranı da EYNİ use case-i çağırır — yəni birində qoyulan yoxlama digərindən yan
    /// keçilə bilməz (CLAUDE.md: «enforce this in domain code, not just UI»).
    /// </summary>
    [Theory]
    [InlineData(SystemLimitKey.BreakCooldownMinutes, "BREAK_COOLDOWN_MINUTES")]
    [InlineData(SystemLimitKey.LunchBreakCooldownMinutes, "LUNCH_BREAK_COOLDOWN_MINUTES")]
    [InlineData(SystemLimitKey.TeaBreakCooldownMinutes, "TEA_BREAK_COOLDOWN_MINUTES")]
    public void Every_cooldown_key_is_a_root_parameter_not_a_hardcoded_constant(
        SystemLimitKey key, string dbKey)
    {
        Assert.Contains(key, SystemLimitUsage.Wired);
        Assert.Equal(dbKey, key.ToDbKey());
    }

    // ─────────────── hər fasilə növü üçün AYRI soyuma ───────────────

    /// <summary>
    /// Nahar soyuması ÇAY fasiləsini bloklamır — «ayrı cooldown» məhz budur.
    /// Ümumi qayda (10 dəq) burada söndürülüb ki, yalnız növ məntiqi sınansın.
    /// </summary>
    [Fact]
    public async Task The_lunch_cooldown_does_not_block_a_tea_break()
    {
        var quotas = new TestLeaveQuotas
        {
            Kind = BreakKind.Tea,
            // Nahardan 5 dəq əvvəl qayıdıb; çay fasiləsi bu gün heç götürülməyib.
            LastLeaveEnds = new BreakCooldownWindows(
                AnyLeaveEnd: Now.AddMinutes(-5), LunchEnd: Now.AddMinutes(-5), TeaEnd: null),
        };
        var uc = Make(quotas, new CooldownLimits(any: 0, lunch: 240, tea: 60));

        var result = await OpenAsync(uc);

        Assert.Equal(LeaveVerificationOutcome.Ok, result.Outcome);
    }

    /// <summary>Öz növü isə bloklayır: iki çay fasiləsi arasında 60 dəqiqə.</summary>
    [Fact]
    public async Task The_tea_cooldown_blocks_a_second_tea_break()
    {
        var quotas = new TestLeaveQuotas
        {
            Kind = BreakKind.Tea,
            LastLeaveEnds = new BreakCooldownWindows(
                AnyLeaveEnd: Now.AddMinutes(-20), LunchEnd: null, TeaEnd: Now.AddMinutes(-20)),
        };
        var uc = Make(quotas, new CooldownLimits(any: 0, lunch: 240, tea: 60));

        var result = await OpenAsync(uc);

        Assert.Equal(LeaveVerificationOutcome.CooldownActive, result.Outcome);
        Assert.Equal(40, result.CooldownRemainingMinutes);
        // Ekran «iki ÇAY fasiləsi arasında» yaza bilsin deyə qayda da qaytarılır.
        Assert.Equal(BreakKind.Tea, result.CooldownRule);
    }

    /// <summary>
    /// Ümumi qayda DÖŞƏMƏDİR: növ soyuması söndürülü olsa belə nahar↔çay növbələşməsi
    /// qapını yan keçə bilmir. Bu olmasaydı «nahar → çay → nahar» zənciri limitsiz olardı.
    /// </summary>
    [Fact]
    public async Task The_general_rule_still_blocks_when_the_employee_alternates_break_types()
    {
        var quotas = new TestLeaveQuotas
        {
            Kind = BreakKind.Tea,
            // Nahardan 3 dəq əvvəl qayıdıb, çay bu gün götürülməyib — növ qaydası susur.
            LastLeaveEnds = new BreakCooldownWindows(
                AnyLeaveEnd: Now.AddMinutes(-3), LunchEnd: Now.AddMinutes(-3), TeaEnd: null),
        };
        var uc = Make(quotas, new CooldownLimits(any: 10, lunch: 0, tea: 0));

        var result = await OpenAsync(uc);

        Assert.Equal(LeaveVerificationOutcome.CooldownActive, result.Outcome);
        Assert.Equal(7, result.CooldownRemainingMinutes);
        Assert.Equal(BreakKind.None, result.CooldownRule);   // ümumi qayda bloklayıb
    }

    /// <summary>
    /// İki qayda eyni anda aktivdirsə UZUN olan göstərilir — qısasını yazsaydıq, işçi
    /// gözləyib yenidən rədd alardı.
    /// </summary>
    [Fact]
    public void When_both_rules_are_active_the_longer_one_is_reported()
    {
        var decision = LeaveQuotaPolicy.EvaluateCooldown(
            BreakKind.Tea,
            new BreakCooldownLimits(AnyLeaveMinutes: 30, LunchMinutes: 240, TeaMinutes: 60),
            new BreakCooldownWindows(
                AnyLeaveEnd: Now.AddMinutes(-10), LunchEnd: null, TeaEnd: Now.AddMinutes(-10)),
            Now);

        Assert.Equal(50, decision.RemainingMinutes);          // 20 deyil
        Assert.Equal(BreakKind.Tea, decision.BlockingRule);
    }

    /// <summary>
    /// Adi icazə (fasilə DEYİL, məs. «Həkimə getmək») yalnız ümumi qaydaya tabedir —
    /// nahar/çay soyumaları ona tətbiq olunmur.
    /// </summary>
    [Fact]
    public void A_regular_leave_is_only_subject_to_the_general_rule()
    {
        var decision = LeaveQuotaPolicy.EvaluateCooldown(
            BreakKind.None,
            new BreakCooldownLimits(AnyLeaveMinutes: 0, LunchMinutes: 240, TeaMinutes: 60),
            new BreakCooldownWindows(
                AnyLeaveEnd: Now.AddMinutes(-1), LunchEnd: Now.AddMinutes(-1), TeaEnd: Now.AddMinutes(-1)),
            Now);

        Assert.False(decision.IsBlocked);
    }

    /// <summary>
    /// Hər üç hədd söndürülübsə sonuncu qayıdışlar ÜMUMİYYƏTLƏ oxunmur — nəticəsi
    /// işlənməyəcək sorğu hər icazə açılışına əlavə baza gediş-gəlişi olardı.
    /// </summary>
    [Fact]
    public async Task With_every_cooldown_switched_off_the_reader_is_not_even_queried()
    {
        var quotas = new TestLeaveQuotas { Kind = BreakKind.Tea };
        var uc = Make(quotas, new CooldownLimits(any: 0, lunch: 0, tea: 0));

        var result = await OpenAsync(uc);

        Assert.Equal(LeaveVerificationOutcome.Ok, result.Outcome);
        Assert.Equal(0, quotas.LastLeaveEndsReads);
    }

    // ─────────────── köməkçilər ───────────────

    /// <summary>Kataloqdan 15 dəqiqəlik növ ilə STEP 1 açır.</summary>
    private static Task<LeaveOpenResult> OpenAsync(LeaveVerificationUseCase uc)
        => uc.OpenLeaveAsync(Tenant, Employee, Store, employeeIsInStore: true,
            leaveTypeId: StubLeaveTypeCatalog.OfMinutes(15));

    private static LeaveVerificationUseCase Make(
        ILeaveQuotaReader quotas, ISystemLimits limits, Repo? repo = null)
    {
        var clock = new FixedClock(Now);
        return new LeaveVerificationUseCase(
            repo ?? new Repo(), clock, new NoopDispatcher(), new NoopAudit(),
            new FineIssuanceUseCase(new StubFineRepo(), new NoopDispatcher(), clock, new NoopAudit(),
                TestPermissions.AllowAll()),
            limits, TestPermissions.AllowAll(), quotas, new StubLeaveTypeCatalog());
    }

    /// <summary>
    /// Yalnız üç soyuma açarını idarə edir; qalan hədlər söndürülüdür — bu sinif
    /// YALNIZ soyumanı sınayır. Defolt olaraq növ soyumaları da bağlıdır ki, ümumi
    /// qaydanı tək-tək yoxlayan testlər başqa qaydadan təsirlənməsin.
    /// </summary>
    private sealed class CooldownLimits : ISystemLimits
    {
        private readonly int _any;
        private readonly int _lunch;
        private readonly int _tea;

        public CooldownLimits(int any = 0, int lunch = 0, int tea = 0)
        {
            _any = any;
            _lunch = lunch;
            _tea = tea;
        }

        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(DefaultLimits.Get(key) ?? string.Empty);

        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(key switch
            {
                SystemLimitKey.BreakCooldownMinutes => _any,
                SystemLimitKey.LunchBreakCooldownMinutes => _lunch,
                SystemLimitKey.TeaBreakCooldownMinutes => _tea,
                SystemLimitKey.LunchBreakDailyCount or SystemLimitKey.TeaBreakDailyCount
                    or SystemLimitKey.MonthlyLeaveMinutesLimit => 0,
                _ => int.TryParse(DefaultLimits.Get(key), out var v) ? v : 0,
            });

        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(decimal.TryParse(DefaultLimits.Get(key), out var v) ? v : 0m);

        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(false);
    }

    private sealed class Repo : ILeaveRequestRepository
    {
        public List<KompasOS.Core.Domain.Leaves.LeaveRequest> Saved { get; } = new();

        public Task<KompasOS.Core.Domain.Leaves.LeaveRequest?> GetOpenForEmployeeAsync(Guid t, Guid e, CancellationToken ct = default)
            => Task.FromResult<KompasOS.Core.Domain.Leaves.LeaveRequest?>(null);
        public Task<KompasOS.Core.Domain.Leaves.LeaveRequest?> GetOpenForEmployeeForUpdateAsync(Guid t, Guid e, CancellationToken ct = default)
            => Task.FromResult<KompasOS.Core.Domain.Leaves.LeaveRequest?>(null);
        public Task<KompasOS.Core.Domain.Leaves.LeaveRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult<KompasOS.Core.Domain.Leaves.LeaveRequest?>(null);
        public Task<IReadOnlyList<KompasOS.Core.Domain.Leaves.LeaveRequest>> ListPendingVerificationAsync(
            Guid tenantId, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<KompasOS.Core.Domain.Leaves.LeaveRequest>>(
                Array.Empty<KompasOS.Core.Domain.Leaves.LeaveRequest>());
        public Task SaveAsync(KompasOS.Core.Domain.Leaves.LeaveRequest request, CancellationToken ct = default)
        {
            Saved.Add(request);
            return Task.CompletedTask;
        }
    }

    private sealed class StubFineRepo : IFineRepository
    {
        public Task<KompasOS.Core.Domain.Fines.Fine?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult<KompasOS.Core.Domain.Fines.Fine?>(null);
        public Task<KompasOS.Core.Domain.Fines.Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default)
            => Task.FromResult<KompasOS.Core.Domain.Fines.Fine?>(null);
        public Task<IReadOnlyList<KompasOS.Core.Domain.Fines.Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<KompasOS.Core.Domain.Fines.Fine>>(
                Array.Empty<KompasOS.Core.Domain.Fines.Fine>());
        public Task SaveAsync(KompasOS.Core.Domain.Fines.Fine fine, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<KompasOS.Core.Domain.IDomainEvent> events, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FixedClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        public FixedClock(DateTimeOffset now) => _now = now;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((_now, TimeTrustLevel.ServerVerified));
    }

    /// <summary>Sonuncu qayıdış oxunuşu düşür — fail-closed yolunu açır.</summary>
    private sealed class CooldownReadFails : ILeaveQuotaReader
    {
        public Task<BreakKind> GetBreakKindAsync(TenantScope s, Guid t, CancellationToken ct = default)
            => Task.FromResult(BreakKind.None);
        public Task<int> GetBreaksStartedAsync(TenantScope s, Guid e, DateOnly d, BreakKind k, CancellationToken ct = default)
            => Task.FromResult(0);
        public Task RecordBreakStartedAsync(TenantScope s, Guid e, DateOnly d, BreakKind k, DateTimeOffset at, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<int> GetMonthlyUsedMinutesAsync(TenantScope s, Guid e, DateTimeOffset a, DateTimeOffset b, CancellationToken ct = default)
            => Task.FromResult(0);
        public Task<BreakCooldownWindows> GetLastLeaveEndsAsync(TenantScope s, Guid e, CancellationToken ct = default)
            => throw new InvalidOperationException("baza əlçatmazdır");
        public Task<string?> GetStoreTimeZoneAsync(TenantScope s, Guid st, CancellationToken ct = default)
            => Task.FromResult<string?>("Asia/Baku");
    }
}
