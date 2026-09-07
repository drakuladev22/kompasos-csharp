#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Leaves;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using LeaveRequestAggregate = KompasOS.Core.Domain.Leaves.LeaveRequest;
using LeaveStatus = KompasOS.Core.Domain.Leaves.LeaveStatus;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC bölmə 1, 4 — STEP 3-ün ÇOX-AQREQATLI addımı: icazə təsdiqi ARTIQ faktiki
/// <see cref="Fine"/> sətri yaradır (Python <c>leave_verification.verify_return</c> →
/// <c>step_create_fine</c> ekvivalenti).
/// <para>Kilidlənən qaydalar:</para>
/// <list type="number">
///   <item>Gecikmə varsa cərimə yaradılır; məbləği <c>rate × DelayMinutes</c>-dir
///     (<c>TotalMinutes</c> DEYİL — allowance pul cəriməsinə düşmür).</item>
///   <item>Cərimə bazası VERIFIED faktiki vaxtdır — operatorun klik anı deyil (M-3).</item>
///   <item>Gecikmə yoxdursa cərimə yaradılmır.</item>
///   <item>BR-002: dərəcə 0 olduqda (Root defoltu) pul cəriməsi yaranmır.</item>
///   <item>İdempotentlik: eyni icazə sorğusu üçün İKİNCİ cərimə yaranmır.</item>
///   <item>Cərimə yaradıla bilməsə: icazə VERIFIED qalmır (saga kompensasiyası),
///     audit yazılır və istisna udulmur.</item>
/// </list>
/// </summary>
public class LeaveVerificationFineIssuanceTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-1111111111f1");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-2222222222f1");
    private static readonly Guid Store = new("33333333-3333-3333-3333-3333333333f1");
    private static readonly Guid Op = new("44444444-4444-4444-4444-4444444444f1");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────── 1. Gecikmə → cərimə yaradılır ─────────────────── //

    [Fact]
    public async Task Gecikme_Varsa_Cerime_Yaradilir_Ve_Mebleg_Penalty_Ile_Uygundur()
    {
        // 60 dəq icazə, işçi 90 dəq sonra qayıdıb → 30 dəq gecikmə. Dərəcə 2.50 AZN/dəq.
        var (uc, fines, _) = MakeUc(
            times: new[] { T0, T0.AddMinutes(90), T0.AddMinutes(120) },
            ratePerMinute: 2.50m);

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);
        var r = await uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op);

        Assert.Equal(LeaveVerificationOutcome.Ok, r.Outcome);
        Assert.Equal(30, r.Penalty!.Value.DelayMinutes);

        var fine = Assert.Single(fines.Saved.Values);
        Assert.Same(fine, r.Fine);
        Assert.Equal(FineSource.AutoDelay, fine.Source);
        Assert.Equal(FineStatus.PendingReview, fine.Status);          // işçiyə hələ görünmür
        Assert.Equal(opened.Request.Id, fine.LeaveRequestId);
        Assert.Equal(Store, fine.StoreId);
        Assert.Equal(Emp, fine.EmployeeId);

        // Məbləğ DelayMinutes-ə görədir: 30 × 2.50 = 75.00.
        // TotalMinutes (60 + 2×30 = 120) işlədilsəydi 300.00 çıxardı — o, aylıq DƏQİQƏ
        // büdcəsinin bazasıdır, pul cəriməsinin yox.
        Assert.Equal(new Money(75.00m), fine.Amount);
    }

    [Fact]
    public async Task Hadise_Tavani_Tetbiq_Olunur_DELAY_FINE_MAX_PER_INCIDENT()
    {
        // BUG FIX REQRESSİYASI: əvvəl bu axın `DelayFinePolicy.FromRate(rate)` çağırırdı və
        // o, YALNIZ dərəcəni bilirdi — `DELAY_FINE_MAX_PER_INCIDENT` Root parametrini HEÇ KİM
        // oxumurdu. Yəni operator tavan təyin etdiyini düşünürdü, praktikada tavan yox idi.
        //
        // 60 dəq icazə, 240 dəq sonra qayıdış → 180 dəq gecikmə, dərəcə 2.50 → tavansız 450.00 AZN.
        // 100.00 AZN tavanı ilə nəticə 100.00 olmalıdır.
        var (uc, fines, _) = MakeUc(
            times: new[] { T0, T0.AddMinutes(240), T0.AddMinutes(250) },
            ratePerMinute: 2.50m,
            maxPerIncident: 100.00m);

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);
        var r = await uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op);

        Assert.Equal(LeaveVerificationOutcome.Ok, r.Outcome);
        Assert.Equal(180, r.Penalty!.Value.DelayMinutes);   // gecikmə TAM qeydə alınır

        var fine = Assert.Single(fines.Saved.Values);
        Assert.Equal(new Money(100.00m), fine.Amount);      // 450.00 DEYİL — tavan işlədi
    }

    [Fact]
    public async Task Tavan_Sifir_Olduqda_Mehdudiyyet_Yoxdur()
    {
        // Tavan 0 = «tavansız» (təyin edilməyib), «cərimə yoxdur» DEYİL — bu fərq vacibdir,
        // çünki dərəcədə 0 tam əks mənanı (söndürülüb) daşıyır.
        var (uc, fines, _) = MakeUc(
            times: new[] { T0, T0.AddMinutes(240), T0.AddMinutes(250) },
            ratePerMinute: 2.50m,
            maxPerIncident: 0m);

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);
        await uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op);

        var fine = Assert.Single(fines.Saved.Values);
        Assert.Equal(new Money(450.00m), fine.Amount);      // 180 × 2.50
    }

    [Fact]
    public async Task Tavan_Mebleqden_Boyukdurse_Tesir_Etmir()
    {
        var (uc, fines, _) = MakeUc(
            times: new[] { T0, T0.AddMinutes(90), T0.AddMinutes(120) },
            ratePerMinute: 2.50m,
            maxPerIncident: 1000.00m);

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);
        await uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op);

        var fine = Assert.Single(fines.Saved.Values);
        Assert.Equal(new Money(75.00m), fine.Amount);       // 30 × 2.50, tavandan aşağı
    }

    [Fact]
    public async Task Cerime_Operator_Klik_Anina_Gore_Deyil_Faktiki_Qayidisa_Gore_Hesablanir()
    {
        // M-3 KRİTİK: işçi 90-cı dəqiqədə qayıtdı (STEP 2), operator 240-cı dəqiqədə kliklədi.
        // Klik anı baza olsaydı gecikmə 180 dəq (450 AZN) olardı; doğru cavab 30 dəq (75 AZN).
        var (uc, fines, _) = MakeUc(
            times: new[] { T0, T0.AddMinutes(90), T0.AddMinutes(240) },
            ratePerMinute: 2.50m);

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);
        var r = await uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op);

        Assert.Equal(30, r.Penalty!.Value.DelayMinutes);
        Assert.Equal(new Money(75.00m), Assert.Single(fines.Saved.Values).Amount);
        // İzin auditdə oxunması üçün: cərimənin möhürü təsdiq anıdır (Python `issued_at=verified_at`).
        Assert.Equal(T0.AddMinutes(240), r.Fine!.IssuedAt);
    }

    // ─────────────────── 2. Gecikmə yoxdur → cərimə yoxdur ─────────────────── //

    [Fact]
    public async Task Gecikme_Yoxdursa_Cerime_Yaradilmir()
    {
        // 60 dəq icazə, işçi 45 dəq sonra qayıtdı → gecikmə yoxdur.
        var (uc, fines, _) = MakeUc(
            times: new[] { T0, T0.AddMinutes(45), T0.AddMinutes(50) },
            ratePerMinute: 2.50m);

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);
        var r = await uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op);

        Assert.False(r.Penalty!.Value.IsLate);
        Assert.Null(r.Fine);
        Assert.Empty(fines.Saved);
    }

    [Fact]
    public async Task Erken_Qayidis_Bonus_Yaratmir_Ve_Cerime_Yaratmir()
    {
        // Delay HEÇ VAXT mənfi olmur: 60 dəq icazə, 10 dəqiqədə qayıdış → 0 gecikmə, 0 cərimə.
        var (uc, fines, _) = MakeUc(
            times: new[] { T0, T0.AddMinutes(10), T0.AddMinutes(12) },
            ratePerMinute: 2.50m);

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);
        var r = await uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op);

        Assert.Equal(0, r.Penalty!.Value.DelayMinutes);
        Assert.Equal(60, r.Penalty.Value.TotalMinutes);   // allowance + 2×0
        Assert.Empty(fines.Saved);
    }

    // ─────────────────── 3. BR-002: dərəcə 0 → pul cəriməsi yoxdur ─────────────────── //

    [Fact]
    public async Task Root_Derece_Teyin_Etmeyibse_Gecikme_Olsa_Da_Pul_Cerimesi_Yaranmir()
    {
        // BR-002 (Python `DelayFinePolicy` defoltu 0.00; C#-da `LatenessFinePolicy`) — gecikmə YENƏ qeydə alınır
        // (penalty.DelayMinutes), sadəcə AZN sətri yaranmır.
        var (uc, fines, _) = MakeUc(
            times: new[] { T0, T0.AddMinutes(90), T0.AddMinutes(120) },
            ratePerMinute: 0m);

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);
        var r = await uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op);

        Assert.Equal(30, r.Penalty!.Value.DelayMinutes);
        Assert.Null(r.Fine);
        Assert.Empty(fines.Saved);
    }

    [Fact]
    public async Task Qusurlu_Menfi_Derece_Cerime_Yaratmir_Axini_Bloklamir()
    {
        // Python `from_limits`: mənfi dəyər istisna atmır, 0-a sıxılır (fail-safe).
        var (uc, fines, _) = MakeUc(
            times: new[] { T0, T0.AddMinutes(90), T0.AddMinutes(120) },
            ratePerMinute: -5m);

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);
        var r = await uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op);

        Assert.Equal(LeaveVerificationOutcome.Ok, r.Outcome);
        Assert.Empty(fines.Saved);
    }

    // ─────────────────── 4. İdempotentlik ─────────────────── //

    [Fact]
    public async Task Eyni_Leave_Request_Ucun_Ikinci_Cehd_Ikinci_Cerime_Yaratmir()
    {
        // Ssenari: birinci təsdiq DB-yə yazıldı, lakin cavab UI-a çatmadı (şəbəkə) və
        // operator təkrar kliklədi. Aqreqat statusu artıq VERIFIED-dir → InvalidState,
        // cərimə isə İKİNCİ dəfə YARADILMIR.
        var (uc, fines, _) = MakeUc(
            times: new[] { T0, T0.AddMinutes(90), T0.AddMinutes(120), T0.AddMinutes(121) },
            ratePerMinute: 2.50m);

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);

        var first = await uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op);
        var second = await uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request.Id, Op);

        Assert.Equal(LeaveVerificationOutcome.Ok, first.Outcome);
        Assert.Equal(LeaveVerificationOutcome.InvalidState, second.Outcome);
        Assert.Single(fines.Saved);
    }

    [Fact]
    public void Idempotentlik_Aciari_Leave_Request_Id_Den_Determinist_Qurulur()
    {
        // Açar mənbə qeydin ID-sindən HESABLANIR — saxlanılmır. Proses çökdükdən sonra
        // yenidən icra eyni açarı verir, repo mövcud cəriməni qaytarır.
        var leaveId = new Guid("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var a = FineIssuanceUseCase.AutoDelayIdempotencyKey(Tenant, leaveId);
        var b = FineIssuanceUseCase.AutoDelayIdempotencyKey(Tenant, leaveId);
        var other = FineIssuanceUseCase.AutoDelayIdempotencyKey(Tenant, Guid.NewGuid());
        var otherTenant = FineIssuanceUseCase.AutoDelayIdempotencyKey(Guid.NewGuid(), leaveId);

        Assert.Equal(a, b);
        Assert.NotEqual(Guid.Empty, a);
        Assert.NotEqual(a, other);
        Assert.NotEqual(a, otherTenant);
    }

    [Fact]
    public async Task Repo_Ayni_Aciarla_Movcud_Cerimeni_Qaytarirsa_Yeni_Setir_Yaranmir()
    {
        // Retry ssenarisi DB tərəfindən: cərimə ARTIQ yazılıb (əvvəlki icra), icazə isə
        // hələ 🟡-dır (birinci icra cərimədən SONRA çökdü). Təkrar təsdiq İKİNCİ cərimə
        // yaratmır — determinist açar mövcud sətri tapır.
        var fines = new InMemoryFineRepo();
        var (uc, _, _) = MakeUc(
            times: new[] { T0, T0.AddMinutes(90), T0.AddMinutes(120) },
            ratePerMinute: 2.50m, fineRepo: fines);

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);

        // Əvvəlki icranın "qalıq" cəriməsini eyni determinist açarla əvvəlcədən yaz.
        var key = FineIssuanceUseCase.AutoDelayIdempotencyKey(Tenant, opened.Request!.Id);
        var preexisting = Fine.Issue(
            Guid.NewGuid(), Tenant, Emp, Store, FineSource.AutoDelay, new Money(75.00m),
            T0.AddMinutes(100), leaveRequestId: opened.Request.Id, idempotencyKey: key);
        await fines.SaveAsync(preexisting);

        var r = await uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request.Id, Op);

        Assert.Equal(LeaveVerificationOutcome.Ok, r.Outcome);
        Assert.Single(fines.Saved);
        Assert.Same(preexisting, r.Fine);
    }

    // ─────────────────── 5. Saga: cərimə uğursuz olarsa ─────────────────── //

    /// <summary>
    /// TAPINTI #12 — <b>kommit olunmuş cərimə də kompensasiya olunmalıdır.</b>
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> saqanın kompensasiyası YALNIZ icazə statusunu geri qaytarırdı.
    /// Cərimə isə artıq DB-yə yazılmış ola bilər — istisna sətir yazıldıqdan SONRA (hadisə
    /// yayımı və ya audit) baş verir. Həmin YETİM sətir <c>PENDING_REVIEW</c> qalır, Aylıq
    /// İcmalda görünür və nəşr olunur: yəni LƏĞV EDİLMİŞ təsdiqə görə işçidən pul kəsilir.
    /// Python-da bu ikinci kompensasiya (<c>undo_create_fine</c>) var idi, C#-da yox.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_committed_fine_is_reversed_when_the_saga_fails_after_it()
    {
        var leaves = new InMemoryLeaveRepo();
        var fines = new InMemoryFineRepo();
        var clock = new QueueClock(new[] { T0, T0.AddMinutes(90), T0.AddMinutes(120) });
        var audit = new RecordingAudit();

        // Cərimə repo-su İŞLƏYİR; sınan yer cərimə yazıldıqdan SONRAKI hadisə yayımıdır.
        var uc = new LeaveVerificationUseCase(
            leaves, clock, new NoopDispatcher(), audit,
            new FineIssuanceUseCase(fines, new ExplodingDispatcher(), clock, audit, AlwaysAllowPermissions.Instance),
            new StubLimits(2.50m),
            TestPermissions.AllowAll(), TestLeaveQuotas.Unlimited, new StubLeaveTypeCatalog());

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true,
            leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op));

        // İcazə geri qaytarılıb...
        Assert.Equal(LeaveStatus.PendingReturnVerification, leaves.All[opened.Request!.Id].Status);

        // ...VƏ yetim cərimə ləğv edilib (əvvəl PENDING_REVIEW qalırdı).
        var fine = Assert.Single(fines.Saved.Values);
        Assert.Equal(FineStatus.Reversed, fine.Status);
        Assert.True(fine.Amount.IsZero);
        Assert.Contains(audit.Actions, a => a.StartsWith("fine.compensated.auto_delay", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cerime_Ugursuz_Olarsa_Istisna_Udulmur_Ve_Audit_Yazilir()
    {
        var audit = new RecordingAudit();
        var (uc, _, leaves) = MakeUc(
            times: new[] { T0, T0.AddMinutes(90), T0.AddMinutes(120) },
            ratePerMinute: 2.50m, fineRepo: new ExplodingFineRepo(), audit: audit);

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op));

        Assert.Contains("leave.step3.fine_failed", audit.Actions);
        // Uğur sətri YAZILMIR — əks halda hesabatda "təsdiqləndi" görünərdi.
        Assert.DoesNotContain("leave.step3.verified_late", audit.Actions);
    }

    [Fact]
    public async Task Cerime_Ugursuz_Olarsa_Icaze_Verified_Qalmir_Kompensasiya_Isleyir()
    {
        // SAGA: birinci addım (status) commit olundu, ikinci addım (cərimə) çökdü →
        // birinci addım geri alınır, əks halda gecikmə əbədi itərdi (təkrar təsdiq
        // artıq mümkün olmazdı) və işçi cəriməsiz "təsdiqlənmiş" görünərdi.
        var (uc, _, leaves) = MakeUc(
            times: new[] { T0, T0.AddMinutes(90), T0.AddMinutes(120) },
            ratePerMinute: 2.50m, fineRepo: new ExplodingFineRepo());

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op));

        var stored = leaves.All[opened.Request!.Id];
        Assert.Equal(LeaveStatus.PendingReturnVerification, stored.Status);
        Assert.Null(stored.Penalty);
        Assert.Null(stored.VerifiedAt);
        Assert.Null(stored.VerifiedBy);
        Assert.Null(stored.ActualReturnTime);
    }

    [Fact]
    public async Task Kompensasiyadan_Sonra_Ikinci_Cehd_Ugurla_Cerime_Yaradir()
    {
        // Kompensasiyanın MƏNASI budur: nasazlıq keçdikdən sonra operator təkrar
        // təsdiqləyə bilir və gecikmə itmir.
        var fines = new FlakyFineRepo(failFirst: true);
        var (uc, _, leaves) = MakeUc(
            times: new[] { T0, T0.AddMinutes(90), T0.AddMinutes(120), T0.AddMinutes(130) },
            ratePerMinute: 2.50m, fineRepo: fines);

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op));

        var retry = await uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op);

        Assert.Equal(LeaveVerificationOutcome.Ok, retry.Outcome);
        Assert.Equal(30, retry.Penalty!.Value.DelayMinutes);
        Assert.Single(fines.Saved);
        Assert.Equal(LeaveStatus.Verified, leaves.All[opened.Request.Id].Status);
    }

    [Fact]
    public async Task Kompensasiya_Ugursuz_Olarsa_Pending_Reconciliation_Yazilir()
    {
        // İkiqat nasazlıq: cərimə də, kompensasiya yazısı da alınmır. Tutarsız hal
        // SÜKUTLA qalmır — audit sətri əl ilə uzlaşdırma tələb olunduğunu bildirir.
        var audit = new RecordingAudit();
        var leaves = new FailOnRevertLeaveRepo();
        var uc = Build(leaves, new QueueClock(new[] { T0, T0.AddMinutes(90), T0.AddMinutes(120) }),
            audit, new ExplodingFineRepo(), rate: 2.50m);

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);
        leaves.FailOnRevert = true;   // STEP 1/2 yazıları keçdi; yalnız kompensasiya çökür

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op));

        Assert.Contains("leave.step3.pending_reconciliation", audit.Actions);
        Assert.DoesNotContain("leave.step3.fine_failed", audit.Actions);
    }

    // ─────────────────── 6. Mağaza sərhədi cərimə addımında ─────────────────── //

    [Fact]
    public async Task Aqreqatin_Magazasi_Scope_Xaricindedirsə_Mutasiyadan_Evvel_Bloklanir()
    {
        // UI-dan gələn `leaveStoreId` doğru, aqreqatın öz `StoreId`-si isə scope xaricində —
        // cərimə həmin mağazaya yazılacaqdı. Fail-closed: icazə heç mutasiya olunmur.
        var otherStore = new Guid("55555555-5555-5555-5555-5555555555f1");
        var (uc, fines, leaves) = MakeUc(
            times: new[] { T0, T0.AddMinutes(90), T0.AddMinutes(120) }, ratePerMinute: 2.50m);

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, otherStore, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);

        var kioskScope = StoreScope.SingleStore(TenantScope.Create(Tenant), Store);
        await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.VerifyReturnAsync(kioskScope, Store, Tenant, opened.Request!.Id, Op));

        Assert.Equal(LeaveStatus.PendingReturnVerification, leaves.All[opened.Request!.Id].Status);
        Assert.Empty(fines.Saved);
    }

    // ─────────────────── SƏLAHİYYƏT QAPISI (Python `_require_camera_permission`) ───────────────────
    //
    // Bu qapı C#-da ÜMUMİYYƏTLƏ yox idi: `can_verify_returns` və `can_override_return_time`
    // flag-ləri bütün production kodunda SIFIR dəfə yoxlanılırdı. Yol indi PUL kəsintisi
    // yaratdığı üçün qapı məcburidir.

    [Fact]
    public async Task Selahiyyet_Yoxdursa_Tesdiq_Redd_Olunur_Ve_Cerime_Yaranmir()
    {
        var (uc, fines, leaves) = MakeUcWithPermissions(
            new[] { T0, T0.AddMinutes(90), T0.AddMinutes(95) }, ratePerMinute: 2.50m,
            permissions: TestPermissions.DenyAll());

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);

        var r = await uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op);

        Assert.Equal(LeaveVerificationOutcome.PermissionDenied, r.Outcome);
        // Fail-closed: heç bir mutasiya baş verməyib.
        Assert.Equal(LeaveStatus.PendingReturnVerification, leaves.All[opened.Request!.Id].Status);
        Assert.Empty(fines.Saved);
    }

    [Fact]
    public async Task CanVerifyReturns_Varsa_Tesdiq_Kecir()
    {
        var (uc, fines, _) = MakeUcWithPermissions(
            new[] { T0, T0.AddMinutes(90), T0.AddMinutes(95) }, ratePerMinute: 2.50m,
            permissions: TestPermissions.Only(Permission.CanVerifyReturns));

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);

        var r = await uc.VerifyReturnAsync(Scope(), Store, Tenant, opened.Request!.Id, Op);

        Assert.Equal(LeaveVerificationOutcome.Ok, r.Outcome);
        Assert.Single(fines.Saved);
    }

    [Fact]
    public async Task Aciq_Vaxt_Ucun_Ayrica_Override_Flagi_Telebolunur()
    {
        // Yalnız `can_verify_returns` var — açıq vaxt ötürmək `can_override_return_time`
        // tələb edir. Əks halda operator vaxtı dəyişib cəriməni SIFIRLAYA bilərdi.
        var (uc, fines, leaves) = MakeUcWithPermissions(
            new[] { T0, T0.AddMinutes(120), T0.AddMinutes(125) }, ratePerMinute: 2.50m,
            permissions: TestPermissions.Only(Permission.CanVerifyReturns));

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);

        var r = await uc.VerifyReturnAsync(
            Scope(), Store, Tenant, opened.Request!.Id, Op,
            explicitActualReturnTime: T0.AddMinutes(61));

        Assert.Equal(LeaveVerificationOutcome.PermissionDenied, r.Outcome);
        Assert.Equal(LeaveStatus.PendingReturnVerification, leaves.All[opened.Request!.Id].Status);
        Assert.Empty(fines.Saved);
    }

    [Fact]
    public async Task Her_Iki_Flag_Varsa_Aciq_Vaxt_Qebul_Olunur()
    {
        // Təsdiq vaxtı 100 seçilib ki, açıq vaxtla (90) delta 10 dəq olsun — yəni
        // 30 dəqiqəlik dual-control həddindən AŞAĞI. Hədd-üstü hal ayrıca testdədir.
        var (uc, fines, _) = MakeUcWithPermissions(
            new[] { T0, T0.AddMinutes(100), T0.AddMinutes(100) }, ratePerMinute: 2.50m,
            permissions: TestPermissions.Only(
                Permission.CanVerifyReturns, Permission.CanOverrideReturnTime));

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);

        var r = await uc.VerifyReturnAsync(
            Scope(), Store, Tenant, opened.Request!.Id, Op,
            explicitActualReturnTime: T0.AddMinutes(90));

        Assert.Equal(LeaveVerificationOutcome.Ok, r.Outcome);
        // 90 dəq keçib, 60 icazə → 30 gecikmə × 2.50 = 75.00
        Assert.Single(fines.Saved);
    }

    [Fact]
    public async Task Hedd_Ustu_Aciq_Vaxt_Icaze_Olsa_Bele_Kecmir()
    {
        // İcazə VARDIR, amma 30+ dəqiqəlik düzəliş təsdiq ekranından keçməməlidir —
        // dual-control ikinci təsdiqi `ApplyManualOverride` yolunda gözlənilir.
        // Səlahiyyət qapısı ilə dual-control həddi AYRI qorumalardır; bu test
        // ikincisinin birincidən asılı olmadığını kilidləyir.
        var (uc, fines, leaves) = MakeUcWithPermissions(
            new[] { T0, T0.AddMinutes(120), T0.AddMinutes(120) }, ratePerMinute: 2.50m,
            permissions: TestPermissions.Only(
                Permission.CanVerifyReturns, Permission.CanOverrideReturnTime));

        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);

        var r = await uc.VerifyReturnAsync(
            Scope(), Store, Tenant, opened.Request!.Id, Op,
            explicitActualReturnTime: T0.AddMinutes(80));   // delta 40 dəq

        Assert.Equal(LeaveVerificationOutcome.InvalidState, r.Outcome);
        Assert.Equal(LeaveStatus.PendingReturnVerification, leaves.All[opened.Request!.Id].Status);
        Assert.Empty(fines.Saved);
    }

    // ─────────────────── köməkçilər ─────────────────── //

    private static StoreScope Scope() => StoreScope.SingleStore(TenantScope.Create(Tenant), Store);

    private static (LeaveVerificationUseCase Uc, InMemoryFineRepo Fines, InMemoryLeaveRepo Leaves) MakeUc(
        DateTimeOffset[] times, decimal ratePerMinute,
        InMemoryFineRepo? fineRepo = null, RecordingAudit? audit = null,
        decimal maxPerIncident = 0m)
    {
        var leaves = new InMemoryLeaveRepo();
        var fines = fineRepo ?? new InMemoryFineRepo();
        var uc = Build(leaves, new QueueClock(times), audit ?? new RecordingAudit(), fines,
                       ratePerMinute, maxPerIncident);
        return (uc, fines, leaves);
    }

    /// <summary>Səlahiyyət qapısını sınamaq üçün — <see cref="IPermissionService"/> təyin edilə bilir.</summary>
    private static (LeaveVerificationUseCase Uc, InMemoryFineRepo Fines, InMemoryLeaveRepo Leaves) MakeUcWithPermissions(
        DateTimeOffset[] times, decimal ratePerMinute, IPermissionService permissions)
    {
        var leaves = new InMemoryLeaveRepo();
        var fines = new InMemoryFineRepo();
        var clock = new QueueClock(times);
        var audit = new RecordingAudit();
        var uc = new LeaveVerificationUseCase(
            leaves, clock, new NoopDispatcher(), audit,
            new FineIssuanceUseCase(fines, new NoopDispatcher(), clock, audit, AlwaysAllowPermissions.Instance),
            new StubLimits(ratePerMinute),
            permissions, TestLeaveQuotas.Unlimited, new StubLeaveTypeCatalog());
        return (uc, fines, leaves);
    }

    private static LeaveVerificationUseCase Build(
        ILeaveRequestRepository leaves, IServerClock clock, IAuditLog audit,
        IFineRepository fines, decimal rate, decimal maxPerIncident = 0m) =>
        new(leaves, clock, new NoopDispatcher(), audit,
            new FineIssuanceUseCase(fines, new NoopDispatcher(), clock, audit, AlwaysAllowPermissions.Instance),
            new StubLimits(rate, maxPerIncident),
            // Bu sinif cərimə/saga davranışını yoxlayır — səlahiyyət qapısı açıq saxlanılır;
            // qapının özü `LeaveVerificationPermissionGateTests`-də sınanır.
            TestPermissions.AllowAll(),
            TestLeaveQuotas.Unlimited, new StubLeaveTypeCatalog());

    /// <summary>Root parametrlərini imitasiya edir: gecikmə dərəcəsi + hadisə tavanı + etiraz pəncərəsi.</summary>
    private sealed class StubLimits : ISystemLimits
    {
        private readonly decimal _rate;
        private readonly decimal _maxPerIncident;

        /// <param name="maxPerIncident">0 = tavan yoxdur (defolt — mövcud testlərin davranışı dəyişmir).</param>
        public StubLimits(decimal rate, decimal maxPerIncident = 0m)
        {
            _rate = rate;
            _maxPerIncident = maxPerIncident;
        }

        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default)
            => new(DefaultLimits.Get(key) ?? string.Empty);
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default)
            => new(key == SystemLimitKey.FineAppealWindowHours ? 72 : 0);
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default)
            => new(key switch
            {
                SystemLimitKey.DelayFineRatePerMinute => _rate,
                SystemLimitKey.DelayFineMaxPerIncident => _maxPerIncident,
                _ => 0m,
            });
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default) => new(false);
    }

    private class InMemoryFineRepo : IFineRepository
    {
        public ConcurrentDictionary<Guid, Fine> Saved { get; } = new();
        private readonly ConcurrentDictionary<(Guid, Guid), Fine> _byIdem = new();

        public Task<Fine?> GetByIdAsync(Guid fineId, CancellationToken ct = default)
            => Task.FromResult(Saved.TryGetValue(fineId, out var f) ? f : null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid tenantId, Guid key, CancellationToken ct = default)
            => Task.FromResult(_byIdem.TryGetValue((tenantId, key), out var f) ? f : null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());
        public virtual Task SaveAsync(Fine fine, CancellationToken ct = default)
        {
            Saved[fine.Id] = fine;
            if (fine.IdempotencyKey is Guid k) _byIdem[(fine.TenantId, k)] = fine;
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Cərimə YAZILIR, lakin sonrakı addım (hadisə yayımı) çökür — saqanın ən təhlükəli
    /// forması: sətir artıq kommit olunub.
    /// </summary>
    private sealed class ExplodingDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
            => events.Count == 0
                ? Task.CompletedTask
                : throw new InvalidOperationException("hadisə yayımı çökdü (test).");
    }

    /// <summary>Cərimə yazısı HƏMİŞƏ çökür — saga kompensasiya qolu üçün.</summary>
    private sealed class ExplodingFineRepo : InMemoryFineRepo
    {
        public override Task SaveAsync(Fine fine, CancellationToken ct = default)
            => throw new InvalidOperationException("fines cədvəlinə yazı alınmadı (test).");
    }

    /// <summary>Birinci yazı çökür, sonrakılar keçir — kompensasiya + təkrar cəhd ssenarisi.</summary>
    private sealed class FlakyFineRepo : InMemoryFineRepo
    {
        private bool _shouldFail;
        public FlakyFineRepo(bool failFirst) => _shouldFail = failFirst;
        public override Task SaveAsync(Fine fine, CancellationToken ct = default)
        {
            if (_shouldFail)
            {
                _shouldFail = false;
                throw new InvalidOperationException("fines cədvəlinə keçici yazı nasazlığı (test).");
            }
            return base.SaveAsync(fine, ct);
        }
    }

    private class InMemoryLeaveRepo : ILeaveRequestRepository
    {
        public ConcurrentDictionary<Guid, LeaveRequestAggregate> All { get; } = new();

        public Task<LeaveRequestAggregate?> GetOpenForEmployeeAsync(Guid t, Guid e, CancellationToken ct = default)
        {
            foreach (var r in All.Values)
                if (r.TenantId == t && r.EmployeeId == e && r.Status.IsOpen())
                    return Task.FromResult<LeaveRequestAggregate?>(r);
            return Task.FromResult<LeaveRequestAggregate?>(null);
        }
        public Task<LeaveRequestAggregate?> GetOpenForEmployeeForUpdateAsync(Guid t, Guid e, CancellationToken ct = default)
            => GetOpenForEmployeeAsync(t, e, ct);
        public Task<LeaveRequestAggregate?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult(All.TryGetValue(id, out var r) ? r : null);
        public Task<IReadOnlyList<LeaveRequestAggregate>> ListPendingVerificationAsync(
            Guid t, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<LeaveRequestAggregate>>(Array.Empty<LeaveRequestAggregate>());
        public virtual Task SaveAsync(LeaveRequestAggregate r, CancellationToken ct = default)
        {
            All[r.Id] = r;
            return Task.CompletedTask;
        }
    }

    /// <summary>Kompensasiya yazısı da çökür — PENDING_RECONCILIATION qolu.</summary>
    private sealed class FailOnRevertLeaveRepo : InMemoryLeaveRepo
    {
        public bool FailOnRevert { get; set; }

        public override Task SaveAsync(LeaveRequestAggregate r, CancellationToken ct = default)
        {
            // Kompensasiya yazısını FORMASINDAN tanıyırıq: revert-dən sonra status yenidən
            // 🟡-dır və Penalty sıfırlanıb (təsdiq yazısında isə status ✅, Penalty doludur).
            if (FailOnRevert && r.Penalty is null && r.Status == LeaveStatus.PendingReturnVerification)
                throw new InvalidOperationException("leave_requests kompensasiya yazısı alınmadı (test).");
            return base.SaveAsync(r, ct);
        }
    }

    private sealed class QueueClock : IServerClock
    {
        private readonly Queue<DateTimeOffset> _times;
        public QueueClock(DateTimeOffset[] times) => _times = new Queue<DateTimeOffset>(times);
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((_times.Count > 0 ? _times.Dequeue() : T0, TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class RecordingAudit : IAuditLog
    {
        public List<string> Actions { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        {
            Actions.Add(action);
            return Task.CompletedTask;
        }
    }
}
