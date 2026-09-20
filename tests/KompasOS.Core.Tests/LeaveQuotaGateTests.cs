using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Application.Leaves;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using LeaveRequest = KompasOS.Core.Domain.Leaves.LeaveRequest;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// FAZA 6 / Y-24 + Y-25 — icazə açılışının KVOTA qapısı.
///
/// <para>
/// <b>Nə sınmışdı:</b> üç Root parametri — <c>LUNCH_BREAK_DAILY_COUNT</c>,
/// <c>TEA_BREAK_DAILY_COUNT</c> (Y-24) və <c>MONTHLY_LEAVE_MINUTES_LIMIT</c> (Y-25) —
/// heç bir kod tərəfindən oxunmurdu. Sahibkar «gündə bir nahar» yazırdı, işçi isə
/// istədiyi qədər fasilə götürürdü; aylıq hədd isə yalnız işdən-çıxma RİSK skorlamasında
/// oxunurdu, icazə axınında YOX.
/// </para>
/// </summary>
public class LeaveQuotaGateTests
{
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Employee = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly Guid Store = Guid.Parse("cccccccc-0000-0000-0000-000000000003");
    private static readonly Guid LunchType = Guid.Parse("dddddddd-0000-0000-0000-000000000004");
    private static readonly DateTimeOffset T0 = new(2026, 3, 10, 9, 0, 0, TimeSpan.Zero);

    /// <summary>1 mart 2026, 01:00Z — Bakıda (UTC+4) artıq 05:00, yəni MART.</summary>
    private static readonly DateTimeOffset MarchFirstEarly = new(2026, 3, 1, 1, 0, 0, TimeSpan.Zero);

    private static LeaveVerificationUseCase Make(
        ILeaveQuotaReader quotas, QuotaLimits limits, Repo? repo = null,
        DateTimeOffset? clockAt = null)
    {
        var clock = new FixedClock(clockAt ?? T0);
        return new LeaveVerificationUseCase(
            repo ?? new Repo(), clock, new NoopDispatcher(), new NoopAudit(),
            new FineIssuanceUseCase(new StubFineRepo(), new NoopDispatcher(), clock, new NoopAudit(),
                TestPermissions.AllowAll()),
            limits, TestPermissions.AllowAll(), quotas, new StubLeaveTypeCatalog());
    }

    /// <summary>
    /// Güzəşt artıq imzadan gəlmir — o, <c>leaveTypeId</c> üzrə KATALOQDAN oxunur
    /// (anti-fraud). Test istənilən müddəti <see cref="StubLeaveTypeCatalog.OfMinutes"/>
    /// ilə növ id-sinə çevirir; növ açıq verilibsə onun öz müddəti işləyir.
    /// </summary>
    private static Task<LeaveOpenResult> Open(LeaveVerificationUseCase uc, Guid? leaveTypeId, int allowance = 0) =>
        uc.OpenLeaveAsync(Tenant, Employee, Store, employeeIsInStore: true,
            leaveTypeId: leaveTypeId ?? StubLeaveTypeCatalog.OfMinutes(allowance));

    // ─────────────── Y-24: gündəlik fasilə həddi ───────────────

    [Fact]
    public async Task Break_within_the_daily_limit_is_allowed_and_counted()
    {
        var quotas = new TestLeaveQuotas { Kind = BreakKind.Lunch, BreaksStarted = 0 };
        var uc = Make(quotas, new QuotaLimits(lunchDaily: 1));

        var result = await Open(uc, LunchType);

        Assert.Equal(LeaveVerificationOutcome.Ok, result.Outcome);
        var recorded = Assert.Single(quotas.Recorded);
        Assert.Equal(BreakKind.Lunch, recorded.Kind);
        Assert.Equal(new DateOnly(2026, 3, 10), recorded.Date);
    }

    /// <summary>
    /// SPEC 10843 / 10908 / 11530 — gündəlik fasilə sayının aşılması <b>BLOKLAMIR</b>:
    /// «aşılanda yalnız xəbərdarlıq göstərilir, STEP1 DAVAM EDİR».
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> ikinci nahar fasiləsi tamamilə rədd edilirdi
    /// (<c>BreakLimitReached</c> + <c>Request = null</c>) və bu testin özü həmin SƏHV
    /// davranışı kilidləyirdi. Daha pisi: rədd sayğacın da artmasının qarşısını alırdı,
    /// yəni hədd bir dəfə dolandan sonra sistem ümumiyyətlə saymağı dayandırırdı —
    /// «neçə dəfə aşılıb» sualının cavabı əbədi olaraq «bir dəfə» qalırdı.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Second_lunch_break_is_allowed_with_a_warning_and_still_counted()
    {
        var quotas = new TestLeaveQuotas { Kind = BreakKind.Lunch, BreaksStarted = 1 };
        var uc = Make(quotas, new QuotaLimits(lunchDaily: 1));

        var result = await Open(uc, LunchType);

        Assert.Equal(LeaveVerificationOutcome.Ok, result.Outcome);
        Assert.NotNull(result.Request);
        Assert.Equal(LeaveQuotaWarning.BreakLimitExceeded, result.Warning);
        Assert.Single(quotas.Recorded);   // sayğac ARTIR — ölçmə donmur
    }

    /// <summary>Çay fasiləsi ÖZ həddi ilə ölçülür — nahar sayğacı ona təsir etmir.</summary>
    [Fact]
    public async Task Tea_break_uses_its_own_limit()
    {
        var quotas = new TestLeaveQuotas { Kind = BreakKind.Tea, BreaksStarted = 2 };
        var uc = Make(quotas, new QuotaLimits(lunchDaily: 1, teaDaily: 3));

        Assert.Equal(LeaveVerificationOutcome.Ok, (await Open(uc, LunchType)).Outcome);
    }

    /// <summary>
    /// Hədd 0 = HƏDD YOXDUR (limitsiz), qadağa DEYİL. Sıfırı «qadağan» kimi oxusaydıq,
    /// parametri təyin etməmiş hər tenant-da bütün fasilələr birdən bloklanardı.
    /// </summary>
    [Fact]
    public async Task Zero_limit_means_unlimited_not_forbidden()
    {
        var quotas = new TestLeaveQuotas { Kind = BreakKind.Lunch, BreaksStarted = 99 };
        var uc = Make(quotas, new QuotaLimits(lunchDaily: 0));

        Assert.Equal(LeaveVerificationOutcome.Ok, (await Open(uc, LunchType)).Outcome);
    }

    /// <summary>Adi icazə növü (break_kind NULL) gündəlik sayğaca DÜŞMÜR.</summary>
    [Fact]
    public async Task Ordinary_leave_type_is_not_counted_as_a_break()
    {
        var quotas = new TestLeaveQuotas { Kind = BreakKind.None, BreaksStarted = 99 };
        var uc = Make(quotas, new QuotaLimits(lunchDaily: 1));

        var result = await Open(uc, LunchType);

        Assert.Equal(LeaveVerificationOutcome.Ok, result.Outcome);
        Assert.Empty(quotas.Recorded);
    }

    // ─────────────── Y-25: aylıq dəqiqə həddi ───────────────

    [Fact]
    public async Task Leave_within_the_monthly_budget_is_allowed()
    {
        var quotas = new TestLeaveQuotas { MonthlyUsedMinutes = 100 };
        var uc = Make(quotas, new QuotaLimits(monthlyMinutes: 300));

        Assert.Equal(LeaveVerificationOutcome.Ok, (await Open(uc, null, allowance: 60)).Outcome);
    }

    /// <summary>
    /// ƏSAS Y-25 İNVARİANTI: yoxlama TƏLƏB OLUNAN müddəti nəzərə alır. Yalnız istifadə
    /// olunmuşa baxsaydıq, həddə 1 dəqiqə qalmış işçi 3 saatlıq icazə aça bilərdi.
    /// </summary>
    [Fact]
    public async Task Leave_that_would_cross_the_monthly_budget_warns_but_is_allowed()
    {
        var quotas = new TestLeaveQuotas { MonthlyUsedMinutes = 290 };
        var uc = Make(quotas, new QuotaLimits(monthlyMinutes: 300));

        var result = await Open(uc, null, allowance: 60);

        // Aylıq hədd də bloklamır — SPEC 11530 bunu açıq deyir: «MonthlyLeaveUsage
        // (aylıq 240 dəq.) da BLOKLAMIR». Sətir yaradılır, xəbərdarlıq qaytarılır.
        Assert.Equal(LeaveVerificationOutcome.Ok, result.Outcome);
        Assert.NotNull(result.Request);
        Assert.Equal(LeaveQuotaWarning.MonthlyLimitExceeded, result.Warning);
    }

    /// <summary>Hədd aşılmayıbsa xəbərdarlıq da OLMUR — «hər halda xəbərdar et» deyil.</summary>
    [Fact]
    public async Task No_warning_when_nothing_is_exceeded()
    {
        var quotas = new TestLeaveQuotas { MonthlyUsedMinutes = 100 };
        var uc = Make(quotas, new QuotaLimits(monthlyMinutes: 300));

        var result = await Open(uc, null, allowance: 60);

        Assert.Equal(LeaveQuotaWarning.None, result.Warning);
    }

    /// <summary>SƏRHƏD: cəm dəqiqələr həddə BƏRABƏR olarsa keçir (aşmır).</summary>
    [Fact]
    public async Task Exactly_reaching_the_monthly_budget_is_allowed()
    {
        var quotas = new TestLeaveQuotas { MonthlyUsedMinutes = 240 };
        var uc = Make(quotas, new QuotaLimits(monthlyMinutes: 300));

        Assert.Equal(LeaveVerificationOutcome.Ok, (await Open(uc, null, allowance: 60)).Outcome);
    }

    [Fact]
    public async Task Zero_monthly_limit_means_unlimited()
    {
        var quotas = new TestLeaveQuotas { MonthlyUsedMinutes = 99999 };
        var uc = Make(quotas, new QuotaLimits(monthlyMinutes: 0));

        Assert.Equal(LeaveVerificationOutcome.Ok, (await Open(uc, null, allowance: 60)).Outcome);
    }

    // ─────────────── fail-closed ───────────────

    /// <summary>
    /// Kvota faktları oxuna bilmirsə icazə AÇILMIR. Sükutla buraxsaydıq, şəbəkə kəsintisi
    /// Root-un qoyduğu hər həddi müvəqqəti qüvvədən salardı — məhz kəsinti anında
    /// limitsiz fasilə mümkün olardı.
    /// </summary>
    [Fact]
    public async Task Unreadable_quota_facts_block_the_request()
    {
        var uc = Make(new ThrowingQuotas(), new QuotaLimits(lunchDaily: 1));

        var result = await Open(uc, LunchType);

        Assert.Equal(LeaveVerificationOutcome.QuotaUnavailable, result.Outcome);
        Assert.Null(result.Request);
    }

    /// <summary>Filialın qurşağı WINDOWS formatındadırsa da fail-closed — səhv gün sayılmır.</summary>
    [Fact]
    public async Task Invalid_store_timezone_blocks_the_request()
    {
        var quotas = new TestLeaveQuotas { StoreTimeZone = "Azerbaijan Standard Time" };
        var uc = Make(quotas, new QuotaLimits(monthlyMinutes: 300));

        Assert.Equal(LeaveVerificationOutcome.QuotaUnavailable, (await Open(uc, null)).Outcome);
    }

    /// <summary>
    /// Sayğac yazısı sınsa icazə GERİ ALINMIR — o, artıq faktdır. Fasilə itirməkdənsə
    /// bir dəfə artıq icazə vermək daha az zərərlidir.
    /// </summary>
    [Fact]
    public async Task Counter_write_failure_does_not_undo_an_opened_leave()
    {
        var quotas = new CounterFailsQuotas { Kind = BreakKind.Lunch };
        var uc = Make(quotas, new QuotaLimits(lunchDaily: 5));

        var result = await Open(uc, LunchType);

        Assert.Equal(LeaveVerificationOutcome.Ok, result.Outcome);
        Assert.NotNull(result.Request);
    }

    /// <summary>
    /// TAPINTI #15 / #24 — <b>aylıq pəncərə mağazanın qurşağında qurulur.</b>
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> ay ETİKETİ mağazanın YERLİ günündən çıxarılırdı (Y-26), ay
    /// PƏNCƏRƏSİ isə Infrastructure-də <c>TimeSpan.Zero</c> ilə UTC yarımgecəsindən.
    /// İki fərqli təqvim: Bakıda (UTC+4) ayın 1-i yerli 00:00–04:00 arasındakı icazələr
    /// UTC-də hələ ÖNCƏKİ aydadır, etiket isə artıq YENİ aydır — həmin sətirlər nə köhnə,
    /// nə yeni aya sayılırdı və aylıq hədd o saatlarda faktiki olaraq işləmirdi.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Monthly_window_is_built_in_the_store_timezone_not_utc()
    {
        // Server vaxtı: 1 mart 2026, 01:00Z → Bakıda artıq 05:00, YƏNİ mart ayı.
        var quotas = new TestLeaveQuotas { MonthlyUsedMinutes = 0, StoreTimeZone = "Asia/Baku" };
        var uc = Make(quotas, new QuotaLimits(monthlyMinutes: 300), clockAt: MarchFirstEarly);

        await Open(uc, null, allowance: 30);

        Assert.NotNull(quotas.LastMonthWindow);
        var window = quotas.LastMonthWindow!.Value;

        // Mart ayının YERLİ başlanğıcı = 28 fevral 20:00Z (UTC+4).
        Assert.Equal(new DateTimeOffset(2026, 2, 28, 20, 0, 0, TimeSpan.Zero), window.Start);
        Assert.Equal(new DateTimeOffset(2026, 3, 31, 20, 0, 0, TimeSpan.Zero), window.End);

        // Səhv davranış UTC yarımgecəsi verirdi (1 mart 00:00Z) — həmin 4 saatlıq zolaq itirdi.
        Assert.NotEqual(new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), window.Start);
    }

    // ─────────────── saf siyasət ───────────────

    [Theory]
    [InlineData(0, 5, false)]     // hədd yoxdur
    [InlineData(-1, 5, false)]    // mənfi hədd = hədd yoxdur
    [InlineData(2, 1, false)]     // hədd altında
    [InlineData(2, 2, true)]      // tam hədddə — növbəti qadağandır
    [InlineData(2, 3, true)]      // hədd aşılıb
    public void Daily_break_policy_boundaries(int limit, int used, bool reached)
        => Assert.Equal(reached, LeaveQuotaPolicy.IsDailyBreakLimitReached(limit, used));

    [Theory]
    [InlineData(300, 240, 60, false)]   // tam hədddə — keçir
    [InlineData(300, 241, 60, true)]    // bir dəqiqə aşır
    [InlineData(0, 9999, 60, false)]    // hədd yoxdur
    [InlineData(300, -5, 60, false)]    // mənfi istifadə 0 sayılır
    public void Monthly_policy_boundaries(int limit, int used, int requested, bool exceeds)
        => Assert.Equal(exceeds, LeaveQuotaPolicy.WouldExceedMonthlyLimit(limit, used, requested));

    [Fact]
    public void Remaining_minutes_is_null_when_there_is_no_limit_and_never_negative()
    {
        Assert.Null(LeaveQuotaPolicy.RemainingMonthlyMinutes(0, 100));
        Assert.Equal(0, LeaveQuotaPolicy.RemainingMonthlyMinutes(100, 250));
        Assert.Equal(40, LeaveQuotaPolicy.RemainingMonthlyMinutes(100, 60));
    }

    [Fact]
    public void Break_kind_labels_round_trip_and_reject_unknown_values()
    {
        Assert.Equal("LUNCH", BreakKind.Lunch.ToDbLabel());
        Assert.Equal("TEA", BreakKind.Tea.ToDbLabel());
        Assert.Null(BreakKind.None.ToDbLabel());

        Assert.Equal(BreakKind.Lunch, BreakKindExtensions.FromDbLabel("LUNCH"));
        Assert.Equal(BreakKind.None, BreakKindExtensions.FromDbLabel(null));
        Assert.Throws<NotSupportedException>(() => BreakKindExtensions.FromDbLabel("SMOKE"));
    }

    // ─────────────────────────── qoşqular ─────────────────────────── //

    private sealed class QuotaLimits : ISystemLimits
    {
        private readonly int _lunchDaily;
        private readonly int _teaDaily;
        private readonly int _monthlyMinutes;

        public QuotaLimits(int lunchDaily = 0, int teaDaily = 0, int monthlyMinutes = 0)
        {
            _lunchDaily = lunchDaily;
            _teaDaily = teaDaily;
            _monthlyMinutes = monthlyMinutes;
        }

        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(DefaultLimits.Get(key) ?? string.Empty);

        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(key switch
            {
                SystemLimitKey.LunchBreakDailyCount => _lunchDaily,
                SystemLimitKey.TeaBreakDailyCount => _teaDaily,
                SystemLimitKey.MonthlyLeaveMinutesLimit => _monthlyMinutes,
                _ => int.TryParse(DefaultLimits.Get(key), out var v) ? v : 0,
            });

        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(decimal.TryParse(DefaultLimits.Get(key), out var v) ? v : 0m);

        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(false);
    }

    private sealed class ThrowingQuotas : ILeaveQuotaReader
    {
        public Task<BreakCooldownWindows> GetLastLeaveEndsAsync(TenantScope s, Guid e, CancellationToken ct = default)
            => Task.FromResult(default(BreakCooldownWindows));
        public Task<BreakKind> GetBreakKindAsync(TenantScope s, Guid t, CancellationToken ct = default)
            => throw new InvalidOperationException("baza əlçatmazdır");
        public Task<int> GetBreaksStartedAsync(TenantScope s, Guid e, DateOnly d, BreakKind k, CancellationToken ct = default)
            => throw new InvalidOperationException("baza əlçatmazdır");
        public Task RecordBreakStartedAsync(TenantScope s, Guid e, DateOnly d, BreakKind k, DateTimeOffset at, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<int> GetMonthlyUsedMinutesAsync(TenantScope s, Guid e, DateTimeOffset start, DateTimeOffset end, CancellationToken ct = default)
            => throw new InvalidOperationException("baza əlçatmazdır");
        public Task<string?> GetStoreTimeZoneAsync(TenantScope s, Guid st, CancellationToken ct = default)
            => Task.FromResult<string?>("Asia/Baku");
    }

    private sealed class CounterFailsQuotas : ILeaveQuotaReader
    {
        public Task<BreakCooldownWindows> GetLastLeaveEndsAsync(TenantScope s, Guid e, CancellationToken ct = default)
            => Task.FromResult(default(BreakCooldownWindows));
        public BreakKind Kind { get; set; } = BreakKind.Lunch;

        public Task<BreakKind> GetBreakKindAsync(TenantScope s, Guid t, CancellationToken ct = default)
            => Task.FromResult(Kind);
        public Task<int> GetBreaksStartedAsync(TenantScope s, Guid e, DateOnly d, BreakKind k, CancellationToken ct = default)
            => Task.FromResult(0);
        public Task RecordBreakStartedAsync(TenantScope s, Guid e, DateOnly d, BreakKind k, DateTimeOffset at, CancellationToken ct = default)
            => throw new InvalidOperationException("sayğac yazıla bilmədi");
        public Task<int> GetMonthlyUsedMinutesAsync(TenantScope s, Guid e, DateTimeOffset start, DateTimeOffset end, CancellationToken ct = default)
            => Task.FromResult(0);
        public Task<string?> GetStoreTimeZoneAsync(TenantScope s, Guid st, CancellationToken ct = default)
            => Task.FromResult<string?>("Asia/Baku");
    }

    private sealed class Repo : ILeaveRequestRepository
    {
        public List<LeaveRequest> Saved { get; } = new();

        public Task<LeaveRequest?> GetOpenForEmployeeAsync(Guid t, Guid e, CancellationToken ct = default)
            => Task.FromResult<LeaveRequest?>(null);
        public Task<LeaveRequest?> GetOpenForEmployeeForUpdateAsync(Guid t, Guid e, CancellationToken ct = default)
            => Task.FromResult<LeaveRequest?>(null);
        public Task<LeaveRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult<LeaveRequest?>(null);
        public Task<IReadOnlyList<LeaveRequest>> ListPendingVerificationAsync(
            Guid tenantId, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<LeaveRequest>>(Array.Empty<LeaveRequest>());
        public Task SaveAsync(LeaveRequest request, CancellationToken ct = default)
        {
            Saved.Add(request);
            return Task.CompletedTask;
        }
    }

    private sealed class StubFineRepo : IFineRepository
    {
        public Task<Domain.Fines.Fine?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult<Domain.Fines.Fine?>(null);
        public Task<Domain.Fines.Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default)
            => Task.FromResult<Domain.Fines.Fine?>(null);
        public Task<IReadOnlyList<Domain.Fines.Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Domain.Fines.Fine>>(Array.Empty<Domain.Fines.Fine>());
        public Task SaveAsync(Domain.Fines.Fine fine, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<Domain.IDomainEvent> events, CancellationToken ct = default)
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
}
