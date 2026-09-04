#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;

namespace KompasOS.Core.Tests;

/// <summary>
/// İŞƏ GECİKMƏ cəriməsi — STEP C təsdiqinin ÇOX-AQREQATLI addımı
/// (<c>attendance_records</c> + <c>fines</c>).
/// <para>Kilidlənən qaydalar:</para>
/// <list type="number">
///   <item>Gecikmə varsa cərimə yaradılır; məbləğ <see cref="LatenessFinePolicy"/> ilə
///     uyğundur (<c>rate × late_minutes</c>) və mənbə
///     <see cref="FineSource.AutoLateArrival"/>-dır.</item>
///   <item>BR-002: dərəcə 0 olduqda (Root defoltu) pul cəriməsi yaranmır, təsdiq isə keçir.</item>
///   <item>Hadisə tavanı tətbiq olunur (unudulmuş check-out → nəzarətsiz məbləğ olmasın).</item>
///   <item>Gecikmə yoxdursa cərimə yaranmır.</item>
///   <item>Təkrar təsdiq İKİNCİ cərimə yaratmır (həm store idempotentliyi, həm determinist açar).</item>
///   <item>Cərimə uğursuzluğu GİZLƏDİLMİR: istisna udulmur, təsdiq kompensasiya olunur,
///     audit yazılır.</item>
/// </list>
/// <para>
/// Cərimənin bazası klik anı DEYİL — <c>late_minutes</c> DB-nin təsdiq anında
/// <c>UPDATE … RETURNING</c> ilə qaytardığı dəyərdir (CLAUDE.md §5 «VERIFIED time»).
/// </para>
/// </summary>
public class AttendanceApprovalLateArrivalFineTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-1111111111a1");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-2222222222a1");
    private static readonly Guid Store = new("33333333-3333-3333-3333-3333333333a1");
    private static readonly Guid Op = new("44444444-4444-4444-4444-4444444444a1");
    private static readonly Guid RecordId = new("55555555-5555-5555-5555-5555555555a1");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private static StoreScope Scope() => StoreScope.SingleStore(TenantScope.Create(Tenant), Store);

    // ─────────────────── 1. Gecikmə → cərimə yaradılır ─────────────────── //

    [Fact]
    public async Task Gecikme_Varsa_Cerime_Yaranir_Ve_Mebleg_LatenessFinePolicy_Ile_Uygundur()
    {
        // 25 dəq gecikmə, dərəcə 1.50 AZN/dəq, tavan yoxdur → 37.50 AZN.
        var attendance = new FakeAttendanceStore(lateMinutes: 25);
        var fines = new InMemoryFineRepo();
        var uc = Build(attendance, fines, rate: 1.50m, max: 0m);

        var ok = await uc.ApproveAsync(Scope(), Store, RecordId, Op);

        Assert.True(ok);
        var fine = Assert.Single(fines.Saved.Values);
        Assert.Equal(FineSource.AutoLateArrival, fine.Source);
        Assert.Equal(FineStatus.PendingReview, fine.Status);   // işçiyə hələ görünmür
        Assert.Equal(RecordId, fine.AttendanceRecordId);
        Assert.Null(fine.LeaveRequestId);                      // bu, fasilə gecikməsi DEYİL
        Assert.Equal(Tenant, fine.TenantId);
        Assert.Equal(Emp, fine.EmployeeId);
        Assert.Equal(Store, fine.StoreId);
        Assert.Null(fine.IssuedBy);                            // avtomatik: pulu QAYDA kəsir

        // Siyasətin özü ilə tutuşdurulur — düstur testdə TƏKRARLANMIR.
        var expected = LatenessFinePolicy
            .From(LatenessKind.WorkArrival, 1.50m, 0m).AmountFor(25);
        Assert.Equal(expected, fine.Amount);
        Assert.Equal(new Money(37.50m), fine.Amount);
    }

    [Fact]
    public async Task Cerime_Fasile_Gecikmesinden_AYRI_Root_Parametrini_Oxuyur()
    {
        // DELAY_FINE_RATE_PER_MINUTE (fasilə) 9.99 olsa da işə gecikmə ONDAN asılı deyil —
        // iki növ MÜSTƏQİL idarə olunur. Yalnız LATE_ARRIVAL_* açarı oxunmalıdır.
        var attendance = new FakeAttendanceStore(lateMinutes: 10);
        var fines = new InMemoryFineRepo();
        var limits = new StubLimits(lateArrivalRate: 2.00m, lateArrivalMax: 0m, breakReturnRate: 9.99m);
        var uc = Build(attendance, fines, limits);

        await uc.ApproveAsync(Scope(), Store, RecordId, Op);

        Assert.Equal(new Money(20.00m), Assert.Single(fines.Saved.Values).Amount);
    }

    // ─────────────────── 2. BR-002: dərəcə 0 → cərimə yoxdur ─────────────────── //

    [Fact]
    public async Task Root_Derece_Teyin_Etmeyibse_Gecikme_Olsa_Da_Cerime_Yaranmir()
    {
        // BR-002 defoltu (0.00) — gecikmə davamiyyət sətrində QEYDƏ ALINIR, sadəcə AZN
        // sətri yaranmır. Bu, səssiz nasazlıq deyil, Root qərarıdır.
        var attendance = new FakeAttendanceStore(lateMinutes: 45);
        var fines = new InMemoryFineRepo();
        var uc = Build(attendance, fines, rate: 0m, max: 0m);

        var ok = await uc.ApproveAsync(Scope(), Store, RecordId, Op);

        Assert.True(ok);                       // təsdiq NORMAL başa çatır
        Assert.Empty(fines.Saved);
        Assert.Equal("VERIFIED", attendance.Status);
    }

    [Fact]
    public async Task Qusurlu_Menfi_Derece_Cerime_Yaratmir_Ve_Tesdiqi_Bloklamir()
    {
        // `LatenessFinePolicy.From` mənfi dəyəri istisna atmadan 0-a sıxır (fail-safe):
        // qüsurlu Root sətri bütün davamiyyət axınını bloklamamalıdır.
        var attendance = new FakeAttendanceStore(lateMinutes: 45);
        var fines = new InMemoryFineRepo();
        var uc = Build(attendance, fines, rate: -5m, max: -10m);

        Assert.True(await uc.ApproveAsync(Scope(), Store, RecordId, Op));
        Assert.Empty(fines.Saved);
    }

    // ─────────────────── 3. Hadisə tavanı ─────────────────── //

    [Fact]
    public async Task Hadise_Tavani_Tetbiq_Olunur()
    {
        // Unudulmuş check-out: 480 dəq × 2.50 = 1200 AZN. Tavan 50 AZN onu məhdudlaşdırır.
        var attendance = new FakeAttendanceStore(lateMinutes: 480);
        var fines = new InMemoryFineRepo();
        var uc = Build(attendance, fines, rate: 2.50m, max: 50m);

        await uc.ApproveAsync(Scope(), Store, RecordId, Op);

        Assert.Equal(new Money(50m), Assert.Single(fines.Saved.Values).Amount);
    }

    [Fact]
    public async Task Tavan_Sifirdirsa_Limitsizdir()
    {
        // 0 = "tavan yoxdur" (qəsdən limitsiz) — 0 = "cərimə yoxdur" MƏNASINA GƏLMİR.
        var attendance = new FakeAttendanceStore(lateMinutes: 480);
        var fines = new InMemoryFineRepo();
        var uc = Build(attendance, fines, rate: 2.50m, max: 0m);

        await uc.ApproveAsync(Scope(), Store, RecordId, Op);

        Assert.Equal(new Money(1200m), Assert.Single(fines.Saved.Values).Amount);
    }

    // ─────────────────── 4. Gecikmə yoxdur → cərimə yoxdur ─────────────────── //

    [Fact]
    public async Task Gecikme_Yoxdursa_Cerime_Yaranmir()
    {
        var attendance = new FakeAttendanceStore(lateMinutes: 0);
        var fines = new InMemoryFineRepo();
        var uc = Build(attendance, fines, rate: 2.50m, max: 0m);

        Assert.True(await uc.ApproveAsync(Scope(), Store, RecordId, Op));
        Assert.Empty(fines.Saved);
    }

    [Fact]
    public async Task IsLate_False_Olduqda_LateMinutes_Musbet_Olsa_Bele_Cerime_Yaranmir()
    {
        // `is_late` güzəşt (LATE_TOLERANCE_MINUTES) tətbiq olunduqdan SONRAKI qərardır.
        // Xam `late_minutes` müsbət qalsa belə, qərar bayrağı sözü keçəndir — əks halda
        // güzəşt daxilində gələn işçidən pul kəsilərdi.
        var attendance = new FakeAttendanceStore(lateMinutes: 7, isLate: false);
        var fines = new InMemoryFineRepo();
        var uc = Build(attendance, fines, rate: 2.50m, max: 0m);

        Assert.True(await uc.ApproveAsync(Scope(), Store, RecordId, Op));
        Assert.Empty(fines.Saved);
    }

    [Fact]
    public async Task Tesdiq_Tetbiq_Olunmayibsa_Cerime_Yaranmir()
    {
        // Sətir yoxdur / artıq qərar alıb → NOOP. Cərimə YAZILMAMALIDIR, çünki bu çağırış
        // heç nəyi təsdiqləmədi (ikinci operatorun kliki birincinin işini təkrarlamır).
        var attendance = new FakeAttendanceStore(lateMinutes: 30) { Status = "VERIFIED" };
        var fines = new InMemoryFineRepo();
        var audit = new RecordingAudit();
        var uc = Build(attendance, fines, new StubLimits(2.50m, 0m), audit);

        Assert.False(await uc.ApproveAsync(Scope(), Store, RecordId, Op));
        Assert.Empty(fines.Saved);
        Assert.Contains("checkin.step_c.approve_failed", audit.Actions);
        Assert.DoesNotContain("checkin.step_c.approved", audit.Actions);
    }

    // ─────────────────── 5. İdempotentlik ─────────────────── //

    [Fact]
    public async Task Tekrar_Tesdiq_Ikinci_Cerime_Yaratmir()
    {
        // Ssenari: cavab UI-a çatmadı (şəbəkə) və operator təkrar kliklədi. Sətir artıq
        // VERIFIED olduğu üçün ikinci çağırış NOOP-dur — ikiqat pul kəsintisi yoxdur.
        var attendance = new FakeAttendanceStore(lateMinutes: 30);
        var fines = new InMemoryFineRepo();
        var uc = Build(attendance, fines, rate: 2.50m, max: 0m);

        var first = await uc.ApproveAsync(Scope(), Store, RecordId, Op);
        var second = await uc.ApproveAsync(Scope(), Store, RecordId, Op);

        Assert.True(first);
        Assert.False(second);
        Assert.Single(fines.Saved);
    }

    [Fact]
    public async Task Repo_Ayni_Determinist_Aciarla_Movcud_Cerimeni_Qaytarirsa_Yeni_Setir_Yaranmir()
    {
        // Retry ssenarisi DB tərəfindən: cərimə ARTIQ yazılıb (əvvəlki icra), davamiyyət
        // sətri isə hələ PENDING-dir (birinci icra cərimədən SONRA çökdü).
        var attendance = new FakeAttendanceStore(lateMinutes: 30);
        var fines = new InMemoryFineRepo();
        var uc = Build(attendance, fines, rate: 2.50m, max: 0m);

        var key = FineIssuanceUseCase.LateArrivalIdempotencyKey(Tenant, RecordId);
        var preexisting = Fine.Issue(
            Guid.NewGuid(), Tenant, Emp, Store, FineSource.AutoLateArrival, new Money(75.00m),
            T0, attendanceRecordId: RecordId, idempotencyKey: key);
        await fines.SaveAsync(preexisting);

        Assert.True(await uc.ApproveAsync(Scope(), Store, RecordId, Op));
        Assert.Same(preexisting, Assert.Single(fines.Saved.Values));
    }

    [Fact]
    public void Idempotentlik_Aciari_Attendance_Record_Id_Den_Determinist_Qurulur()
    {
        // Açar mənbə qeydin ID-sindən HESABLANIR — saxlanılmır. Proses çökdükdən sonra
        // yenidən icra eyni açarı verir, repo mövcud cəriməni qaytarır.
        var a = FineIssuanceUseCase.LateArrivalIdempotencyKey(Tenant, RecordId);
        var b = FineIssuanceUseCase.LateArrivalIdempotencyKey(Tenant, RecordId);

        Assert.Equal(a, b);
        Assert.NotEqual(Guid.Empty, a);
        Assert.NotEqual(a, FineIssuanceUseCase.LateArrivalIdempotencyKey(Tenant, Guid.NewGuid()));
        Assert.NotEqual(a, FineIssuanceUseCase.LateArrivalIdempotencyKey(Guid.NewGuid(), RecordId));

        // Fasilə gecikməsi ilə TOQQUŞMUR: eyni UUID hər iki mənbədə görünsə belə açarlar ayrıdır.
        Assert.NotEqual(a, FineIssuanceUseCase.AutoDelayIdempotencyKey(Tenant, RecordId));
    }

    // ─────────────────── 6. Saga: cərimə uğursuz olarsa ─────────────────── //

    [Fact]
    public async Task Cerime_Ugursuz_Olarsa_Istisna_Udulmur_Ve_Audit_Yazilir()
    {
        var attendance = new FakeAttendanceStore(lateMinutes: 30);
        var audit = new RecordingAudit();
        var uc = Build(attendance, new ExplodingFineRepo(), new StubLimits(2.50m, 0m), audit);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.ApproveAsync(Scope(), Store, RecordId, Op));

        Assert.Contains("checkin.step_c.fine_failed", audit.Actions);
        // Uğur sətri YAZILMIR — əks halda hesabatda "təsdiqləndi" görünərdi.
        Assert.DoesNotContain("checkin.step_c.approved", audit.Actions);
    }

    [Fact]
    public async Task Cerime_Ugursuz_Olarsa_Tesdiq_Geri_Qaytarilir_Kompensasiya_Isleyir()
    {
        // SAGA: birinci addım (VERIFIED) commit olundu, ikinci addım (cərimə) çökdü →
        // birinci addım geri alınır. Əks halda sətir "təsdiqlənmiş" qalardı və təkrar
        // cəhd mümkün olmazdı (idempotentlik şərti onu bloklayır) — gecikmə əbədi itərdi.
        var attendance = new FakeAttendanceStore(lateMinutes: 30);
        var uc = Build(attendance, new ExplodingFineRepo(), new StubLimits(2.50m, 0m));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.ApproveAsync(Scope(), Store, RecordId, Op));

        Assert.Equal("PENDING_VERIFICATION", attendance.Status);
        Assert.Null(attendance.VerifiedBy);
    }

    [Fact]
    public async Task Kompensasiyadan_Sonra_Ikinci_Cehd_Ugurla_Cerime_Yaradir()
    {
        // Kompensasiyanın MƏNASI budur: nasazlıq keçdikdən sonra operator təkrar
        // təsdiqləyə bilir və gecikmə itmir.
        var attendance = new FakeAttendanceStore(lateMinutes: 30);
        var fines = new FlakyFineRepo(failFirst: true);
        var uc = Build(attendance, fines, new StubLimits(2.50m, 0m));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.ApproveAsync(Scope(), Store, RecordId, Op));

        Assert.True(await uc.ApproveAsync(Scope(), Store, RecordId, Op));
        Assert.Equal(new Money(75.00m), Assert.Single(fines.Saved.Values).Amount);
        Assert.Equal("VERIFIED", attendance.Status);
    }

    [Fact]
    public async Task Kompensasiya_Ugursuz_Olarsa_Pending_Reconciliation_Yazilir()
    {
        // İkiqat nasazlıq: cərimə də, kompensasiya da alınmır. Tutarsız hal SÜKUTLA
        // qalmır — audit sətri əl ilə uzlaşdırma tələb olunduğunu bildirir.
        var attendance = new FakeAttendanceStore(lateMinutes: 30) { FailOnRevert = true };
        var audit = new RecordingAudit();
        var uc = Build(attendance, new ExplodingFineRepo(), new StubLimits(2.50m, 0m), audit);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.ApproveAsync(Scope(), Store, RecordId, Op));

        Assert.Contains("checkin.step_c.pending_reconciliation", audit.Actions);
        Assert.DoesNotContain("checkin.step_c.fine_failed", audit.Actions);
    }

    [Fact]
    public async Task Setrin_Kimliyi_Natamamdirsa_Cerime_Uydurulmur_Fail_Loud()
    {
        // Adapter gecikmə göstərir, amma tenant/işçi/mağaza qaytarmır. `Guid.Empty` ilə
        // cərimə yazmaq YANLIŞ işçinin cibindən pul kəsmək olardı — fail-loud + kompensasiya.
        var attendance = new FakeAttendanceStore(lateMinutes: 30) { ReturnIdentity = false };
        var fines = new InMemoryFineRepo();
        var audit = new RecordingAudit();
        var uc = Build(attendance, fines, new StubLimits(2.50m, 0m), audit);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.ApproveAsync(Scope(), Store, RecordId, Op));

        Assert.Empty(fines.Saved);
        Assert.Equal("PENDING_VERIFICATION", attendance.Status);
        Assert.Contains("checkin.step_c.fine_failed", audit.Actions);
    }

    // ─────────────────── 7. Mağaza/tenant sərhədi cərimə addımında ─────────────────── //

    [Fact]
    public async Task DB_Nin_Qaytardigi_Magaza_Scope_Xaricindedirse_Cerime_Yazilmir()
    {
        // UI doğru `recordStoreId` ötürdü, DB isə BAŞQA mağaza qaytardı (səhv sətir).
        // Cərimə DB dəyərinə yazılacaqdı — defense-in-depth bunu bloklayır.
        var otherStore = new Guid("66666666-6666-6666-6666-6666666666a1");
        var attendance = new FakeAttendanceStore(lateMinutes: 30) { StoreOverride = otherStore };
        var fines = new InMemoryFineRepo();
        var uc = Build(attendance, fines, rate: 2.50m, max: 0m);

        await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ApproveAsync(Scope(), Store, RecordId, Op));

        Assert.Empty(fines.Saved);
        Assert.Equal("PENDING_VERIFICATION", attendance.Status);   // kompensasiya işlədi
    }

    // ─────────────────── köməkçilər ─────────────────── //

    private static AttendanceApprovalUseCase Build(
        IAttendanceStore attendance, IFineRepository fines, decimal rate, decimal max) =>
        Build(attendance, fines, new StubLimits(rate, max));

    private static AttendanceApprovalUseCase Build(
        IAttendanceStore attendance, IFineRepository fines, ISystemLimits limits,
        RecordingAudit? audit = null)
    {
        var log = audit ?? new RecordingAudit();
        var clock = new FixedClock();
        return new AttendanceApprovalUseCase(
            attendance, log,
            new FineIssuanceUseCase(fines, new NoopDispatcher(), clock, log, AlwaysAllowPermissions.Instance),
            limits,
            // K-20: bu testler ICAZELI aktoru modelleşdirir -- icazesiz hal
            // ayrica `AttendanceApprovalPermissionTests`-de yoxlanilir.
            AlwaysAllowPermissions.Instance);
    }

    /// <summary>
    /// <see cref="IAttendanceStore"/>-un vəziyyətli imitasiyası — Supabase impl-i ilə EYNİ
    /// idempotentlik şərti (yalnız <c>PENDING_VERIFICATION</c> təsdiqlənir) və eyni
    /// kompensasiya şərti (yalnız təsdiqi EDƏN operator geri qaytara bilir).
    /// </summary>
    private sealed class FakeAttendanceStore : IAttendanceStore
    {
        private readonly int _lateMinutes;
        private readonly bool _isLate;

        public FakeAttendanceStore(int lateMinutes, bool? isLate = null)
        {
            _lateMinutes = lateMinutes;
            _isLate = isLate ?? lateMinutes > 0;
        }

        public string Status { get; set; } = "PENDING_VERIFICATION";
        public Guid? VerifiedBy { get; private set; }

        /// <summary>Kompensasiya yazısı çökür — PENDING_RECONCILIATION qolu.</summary>
        public bool FailOnRevert { get; set; }

        /// <summary>Adapter müqaviləsinin pozulması: gecikmə var, kimlik yoxdur.</summary>
        public bool ReturnIdentity { get; set; } = true;

        /// <summary>DB-nin qaytardığı mağaza UI-dan gələndən fərqlidir.</summary>
        public Guid? StoreOverride { get; set; }

        public Task<Guid> CreatePendingAsync(Guid employeeId, DateTimeOffset serverTime, CancellationToken ct = default)
            => Task.FromResult(RecordId);

        public Task<AttendanceVerifyResult> VerifyAsync(Guid attendanceId, Guid operatorId, CancellationToken ct = default)
        {
            if (Status != "PENDING_VERIFICATION")
                return Task.FromResult(AttendanceVerifyResult.NotApplied);

            Status = "VERIFIED";
            VerifiedBy = operatorId;
            return Task.FromResult(new AttendanceVerifyResult(
                Ok: true,
                TenantId: ReturnIdentity ? Tenant : null,
                EmployeeId: ReturnIdentity ? Emp : null,
                StoreId: ReturnIdentity ? StoreOverride ?? Store : null,
                IsLate: _isLate,
                LateMinutes: _lateMinutes));
        }

        public Task<bool> RejectAsync(Guid attendanceId, Guid operatorId, string reason, CancellationToken ct = default)
        {
            Status = "REJECTED";
            return Task.FromResult(true);
        }

        public Task<bool> RevertVerificationAsync(Guid attendanceId, Guid operatorId, CancellationToken ct = default)
        {
            if (FailOnRevert)
                throw new InvalidOperationException("attendance_records kompensasiya yazısı alınmadı (test).");
            if (Status != "VERIFIED" || VerifiedBy != operatorId)
                return Task.FromResult(false);

            Status = "PENDING_VERIFICATION";
            VerifiedBy = null;
            return Task.FromResult(true);
        }
    }

    /// <summary>Root parametrlərini imitasiya edir: işə gecikmə dərəcəsi/tavanı + etiraz pəncərəsi.</summary>
    private sealed class StubLimits : ISystemLimits
    {
        private readonly decimal _lateRate;
        private readonly decimal _lateMax;
        private readonly decimal _breakRate;

        public StubLimits(decimal lateArrivalRate, decimal lateArrivalMax, decimal breakReturnRate = 0m)
        {
            _lateRate = lateArrivalRate;
            _lateMax = lateArrivalMax;
            _breakRate = breakReturnRate;
        }

        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default)
            => new(DefaultLimits.Get(key) ?? string.Empty);
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default)
            => new(key == SystemLimitKey.FineAppealWindowHours ? 72 : 0);
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default) => new(key switch
        {
            SystemLimitKey.LateArrivalFineRatePerMinute => _lateRate,
            SystemLimitKey.LateArrivalFineMaxPerIncident => _lateMax,
            SystemLimitKey.DelayFineRatePerMinute => _breakRate,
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

    private sealed class FixedClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((T0, TimeTrustLevel.ServerVerified));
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

/// <summary>
/// <see cref="AttendanceApprovalUseCase"/>-in cərimə asılılıqları MƏCBURİDİR — mağaza
/// sərhədi testləri onları qurmaq məcburiyyətindədir. Bu factory həmin qurğunu bir yerdə
/// saxlayır (cərimə söndürülmüş halda: dərəcə 0).
/// </summary>
internal static class AttendanceApprovalTestFactory
{
    public static AttendanceApprovalUseCase Build(IAttendanceStore attendance, IAuditLog audit)
        => new(attendance, audit,
            new FineIssuanceUseCase(new NullFineRepo(), new NullDispatcher(), new NullClock(), audit, AlwaysAllowPermissions.Instance),
            new ZeroLimits(),
            AlwaysAllowPermissions.Instance);

    private sealed class NullFineRepo : IFineRepository
    {
        public Task<Fine?> GetByIdAsync(Guid fineId, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());
        public Task SaveAsync(Fine fine, CancellationToken ct = default)
            => throw new InvalidOperationException("Bu testdə cərimə yazılmamalıdır (dərəcə 0, gecikmə yoxdur).");
    }

    private sealed class NullDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class NullClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((DateTimeOffset.UnixEpoch, TimeTrustLevel.ServerVerified));
    }

    private sealed class ZeroLimits : ISystemLimits
    {
        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default)
            => new(DefaultLimits.Get(key) ?? string.Empty);
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default) => new(72);
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default) => new(0m);
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default) => new(false);
    }
}
#pragma warning restore CS0618
