// Bu suite senior review-un DATA BÜTÖVLÜYÜ tapıntılarını sabitləşdirir. Hər test bir
// KONKRET qüsuru təsvir edir və düzəliş geri qaytarılsa QIRMIZI olur.
//
// Köhnə (obsolete) overload-lar qəsdən çağırılır: bu testlərin mövzusu store/tenant scope
// deyil, vaxt-etibarlılığı, idempotentlik, audit izi və sərhəd yuvarlaqlaşdırmasıdır.
#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.SalesPoints;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Domain.SalesPoints;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;
// `KompasOS.Core.UseCases` içində eyni adlı DTO-lar var — aqreqat tərəfi açıq seçilir.
using LeaveStatus = KompasOS.Core.Domain.Leaves.LeaveStatus;

namespace KompasOS.Core.Tests;

/// <summary>
/// Senior review — data bütövlüyü reqressiyaları (bənd 1-5).
/// </summary>
public class DataIntegrityRegressionTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Op = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Op2 = new("55555555-5555-5555-5555-555555555555");
    private static readonly Guid FineType = new("66666666-6666-6666-6666-666666666666");
    private static readonly Guid LeaveId = new("77777777-7777-7777-7777-777777777777");
    private static readonly Guid Idem = new("88888888-8888-8888-8888-888888888888");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    // ═══════════════ BƏND 1 — cərimə yazılışı `Untrusted` saatı yoxlamalıdır ═══════════════

    [Fact]
    public async Task Bug1_IssueAutoDelay_Blocked_On_Untrusted_Clock()
    {
        // ƏVVƏL: `var (now, _)` trust-u atırdı → offline kiosk saxta möhürlə cərimə yaza
        // bilirdi və 72-saatlıq etiraz pəncərəsi yazıldığı anda bitmiş ola bilərdi.
        var repo = new InMemoryFineRepo();
        var audit = new RecordingAudit();
        var uc = new FineIssuanceUseCase(repo, new CapturingDispatcher(),
            new FakeClock(T0, TimeTrustLevel.Untrusted), audit, AlwaysAllowPermissions.Instance, new StubFineTypeCatalog().With(FineType, Tenant, 50m), FixedRoles.OperatorOver(Op));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.IssueAutoDelayAsync(Tenant, Emp, Store, LeaveId, new Money(15m), Idem));

        Assert.Empty(repo.Saved);                                     // fail-closed
        Assert.Contains(audit.Actions, a => a.Contains("untrusted_clock"));
    }

    [Fact]
    public async Task Bug1_IssueManual_Blocked_On_Untrusted_Clock()
    {
        var repo = new InMemoryFineRepo();
        var audit = new RecordingAudit();
        var uc = new FineIssuanceUseCase(repo, new CapturingDispatcher(),
            new FakeClock(T0, TimeTrustLevel.Untrusted), audit, AlwaysAllowPermissions.Instance, new StubFineTypeCatalog().With(FineType, Tenant, 50m), FixedRoles.OperatorOver(Op));

        await Assert.ThrowsAsync<InvalidOperationException>(() => uc.IssueManualAsync(
            Tenant, Emp, Store, Op, FineType, new Money(50m), "https://evidence/x.jpg", Idem));

        Assert.Empty(repo.Saved);
        Assert.Contains(audit.Actions, a => a.Contains("untrusted_clock"));
    }

    [Fact]
    public async Task Bug1_Explicit_IssuedAt_Does_Not_Bypass_Trust_Check()
    {
        // 3-STEP axını `issuedAt` ötürür — saat etibarsızsa bu, yoxlamanı YAN KEÇMƏMƏLİDİR.
        var repo = new InMemoryFineRepo();
        var uc = new FineIssuanceUseCase(repo, new CapturingDispatcher(),
            new FakeClock(T0, TimeTrustLevel.Untrusted), new RecordingAudit(), AlwaysAllowPermissions.Instance, new StubFineTypeCatalog().With(FineType, Tenant, 50m), FixedRoles.OperatorOver(Op));

        await Assert.ThrowsAsync<InvalidOperationException>(() => uc.IssueAutoDelayAsync(
            StoreScope.AllStores(TenantScope.Root), Tenant, Emp, Store, LeaveId,
            new Money(15m), Idem, Fine.DefaultAppealWindowHours, issuedAt: T0));

        Assert.Empty(repo.Saved);
    }

    [Fact]
    public async Task Bug1_Trusted_Clock_Still_Issues_Normally()
    {
        var repo = new InMemoryFineRepo();
        var uc = new FineIssuanceUseCase(repo, new CapturingDispatcher(),
            new FakeClock(T0, TimeTrustLevel.ServerVerified), new RecordingAudit(), AlwaysAllowPermissions.Instance, new StubFineTypeCatalog().With(FineType, Tenant, 50m), FixedRoles.OperatorOver(Op));

        var fine = await uc.IssueAutoDelayAsync(Tenant, Emp, Store, LeaveId, new Money(15m), Idem);
        Assert.Equal(T0, fine.IssuedAt);
        Assert.Single(repo.Saved);
    }

    // ═══════════════ BƏND 5 — idempotentlik TOCTOU (SELECT→INSERT yarışı) ═══════════════

    [Fact]
    public async Task Bug5_Duplicate_Insert_Race_Returns_Existing_Fine_Not_Second_Row()
    {
        // ƏVVƏL: SELECT ön-yoxlaması yarışı bağlamırdı və unikal pozuntusu tutulmurdu →
        // ikiqat klik iki `Fine` sətri = işçi iki dəfə cərimələnir.
        var repo = new InMemoryFineRepo();
        var audit = new RecordingAudit();
        var uc = new FineIssuanceUseCase(repo, new CapturingDispatcher(),
            new FakeClock(T0, TimeTrustLevel.ServerVerified), audit, AlwaysAllowPermissions.Instance, new StubFineTypeCatalog().With(FineType, Tenant, 50m), FixedRoles.OperatorOver(Op));

        // Birinci klik normal keçir.
        var first = await uc.IssueManualAsync(
            Tenant, Emp, Store, Op, FineType, new Money(50m), "https://evidence/x.jpg", Idem);

        // İkinci klik SELECT-i "görmür" (yarış simulyasiyası) — DB unikal indeksi işə düşür.
        repo.HideFromIdempotencyLookup = true;
        var second = await uc.IssueManualAsync(
            Tenant, Emp, Store, Op, FineType, new Money(50m), "https://evidence/x.jpg", Idem);

        Assert.Equal(first.Id, second.Id);                            // idempotent nəticə
        Assert.Single(repo.Saved);                                    // İKİNCİ sətir YOXDUR
        Assert.Contains(audit.Actions, a => a.Contains("duplicate_race"));
    }

    [Fact]
    public async Task Bug5_ConcurrentVerificationConflict_Is_Not_Swallowed()
    {
        // Yarış qapağı (uq_fines_one_live_auto_delay_per_leave) idempotentlik DEYİL —
        // Saga kompensasiya edə bilsin deyə sərbəst yuxarı sızmalıdır.
        var repo = new InMemoryFineRepo { ThrowConcurrentConflict = true };
        var uc = new FineIssuanceUseCase(repo, new CapturingDispatcher(),
            new FakeClock(T0, TimeTrustLevel.ServerVerified), new RecordingAudit(), AlwaysAllowPermissions.Instance, new StubFineTypeCatalog().With(FineType, Tenant, 50m), FixedRoles.OperatorOver(Op));

        await Assert.ThrowsAsync<ConcurrentVerificationConflictException>(() =>
            uc.IssueAutoDelayAsync(Tenant, Emp, Store, LeaveId, new Money(15m), Idem));
    }

    // ═══════════════ BƏND 4 — 29:59 sərhədi dual-control-u yan keçməməlidir ═══════════════

    [Fact]
    public void Bug4_Override_29min59sec_Still_Requires_DualControl()
    {
        // ƏVVƏL: `(int)29.98` → `29` → `29 >= 30` YALAN → ikinci təsdiq TƏLƏB OLUNMURDU.
        var req = Pending();
        var systemTime = T0.AddMinutes(60);
        var overridden = systemTime.AddSeconds(-1799);   // 29 dəq 59 san

        var over = req.ApplyManualOverride(Op, overridden, systemTime, "səbəb ən azı on simvol");

        Assert.Equal(30, over.DeltaMinutes);
        Assert.True(over.RequiresDualControl);
        Assert.True(over.IsPendingApproval);
        Assert.False(over.IsEffective);                  // fail-closed
    }

    [Fact]
    public void Bug4_Override_Exactly_30min_Unchanged()
    {
        // Sərhədin ÖZÜ sürüşməməlidir — tam 30 dəqiqə hələ də 30-dur (31 deyil).
        var req = Pending();
        var over = req.ApplyManualOverride(Op, T0.AddMinutes(30), T0.AddMinutes(60), "səbəb ən azı on simvol");
        Assert.Equal(30, over.DeltaMinutes);
        Assert.True(over.RequiresDualControl);
    }

    [Fact]
    public void Bug4_Override_Well_Under_Threshold_Still_Effective()
    {
        // Tavan yuvarlaqlaşdırma aşağı deltaları dual-control-a SÜRÜKLƏMƏMƏLİDİR.
        var req = Pending();
        var over = req.ApplyManualOverride(Op, T0.AddMinutes(45), T0.AddMinutes(60), "səbəb ən azı on simvol");
        Assert.Equal(15, over.DeltaMinutes);
        Assert.False(over.RequiresDualControl);
        Assert.True(over.IsEffective);
    }

    [Fact]
    public void Bug4_Escalation_At_44min59sec_Fires()
    {
        // ƏVVƏL: 44:59 → `44` → `44 < 45` → HR_Admin/Store Manager bildirişi gecikirdi.
        var req = Pending();                              // ReturnClaimedTime = T0+30
        var claimed = T0.AddMinutes(30);

        Assert.True(req.EscalateTimeout(claimed.AddSeconds(2699), timeoutMinutes: 45));
        Assert.Equal(LeaveStatus.TimeoutEscalated, req.Status);
    }

    [Fact]
    public void Bug4_Escalation_At_44min00sec_Does_Not_Fire()
    {
        // Tavan yuvarlaqlaşdırma eskalasiyanı BİR DƏQİQƏDƏN ÇOX qabağa çəkməməlidir.
        var req = Pending();
        var claimed = T0.AddMinutes(30);

        Assert.False(req.EscalateTimeout(claimed.AddMinutes(44), timeoutMinutes: 45));
        Assert.Equal(LeaveStatus.PendingReturnVerification, req.Status);
    }

    [Fact]
    public void Bug4_Override_Expiry_At_44min59sec_Fires()
    {
        // ManualOverride.WaitingMinutes də kəsirdi — gözləyən düzəliş bir dövr artıq asılı qalırdı.
        var req = Pending();
        var systemTime = T0.AddMinutes(60);
        var over = req.ApplyManualOverride(Op, T0.AddMinutes(20), systemTime, "səbəb ən azı on simvol");
        Assert.True(over.RequiresDualControl);

        Assert.True(req.ExpireOverride(systemTime.AddSeconds(2699), timeoutMinutes: 45));
        Assert.True(over.IsRejected);
        Assert.Null(over.RejectedBy);                     // qərarı insan vermədi
    }

    [Theory]
    // saniyə, gözlənilən dəqiqə — TAVAN (sərhəddə nəzarətin xeyrinə).
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(59, 1)]
    [InlineData(60, 1)]
    [InlineData(61, 2)]
    [InlineData(1799, 30)]     // 29:59 → 30 (dual-control həddi)
    [InlineData(1800, 30)]     // 30:00 → 30 (sərhəd sürüşmür)
    [InlineData(2699, 45)]     // 44:59 → 45 (eskalasiya həddi)
    [InlineData(2700, 45)]
    [InlineData(-90, 0)]       // mənfi müddət → 0 (mütləq qiymət çağıranda alınır)
    public void Bug4_MinuteRounding_Uses_Ceiling(int seconds, int expected)
    {
        Assert.Equal(expected, MinuteRounding.CeilingMinutes(TimeSpan.FromSeconds(seconds)));
    }

    [Theory]
    [InlineData(-1799, 30)]
    [InlineData(1799, 30)]
    public void Bug4_MinuteRounding_Abs_Is_Direction_Independent(int seconds, int expected)
    {
        Assert.Equal(expected, MinuteRounding.AbsCeilingMinutes(TimeSpan.FromSeconds(seconds)));
    }

    // ═══════════════ BƏND 3 — gözləyən override sükutla əvəzlənməməlidir ═══════════════

    [Fact]
    public void Bug3_Pending_Override_Cannot_Be_Silently_Replaced()
    {
        // İSTİSMAR: 60 dəqiqəlik düzəliş (təsdiq gözləyir) → 20 dəqiqəlik ikinci düzəliş
        // hədddən aşağı olduğu üçün DƏRHAL effektiv olurdu və HR təsdiqi lazımsız qalırdı.
        var req = Pending();
        var systemTime = T0.AddMinutes(90);
        var pending = req.ApplyManualOverride(Op, T0.AddMinutes(30), systemTime, "birinci düzəliş səbəbi");
        Assert.True(pending.IsPendingApproval);

        var ex = Assert.Throws<InvalidOperationException>(() =>
            req.ApplyManualOverride(Op, systemTime.AddMinutes(-20), systemTime, "ikinci düzəliş səbəbi"));
        Assert.Contains("təsdiq gözləyən", ex.Message);

        Assert.Same(pending, req.Override);               // HR-ın baxdığı obyekt YERİNDƏDİR
        Assert.False(req.Override!.IsEffective);
    }

    [Fact]
    public void Bug3_Pending_Override_Blocks_Explicit_Time_At_Verification()
    {
        // Eyni dəlik təsdiq anındakı açıq-vaxt yolunda da vardı.
        var req = Pending();
        var systemTime = T0.AddMinutes(90);
        req.ApplyManualOverride(Op, T0.AddMinutes(30), systemTime, "birinci düzəliş səbəbi");

        Assert.Throws<InvalidOperationException>(() =>
            req.VerifyReturn(Op, systemTime, actualReturnTime: systemTime.AddMinutes(-20)));
        Assert.Equal(LeaveStatus.PendingReturnVerification, req.Status);
    }

    [Fact]
    public void Bug3_Rejected_Override_Does_Not_Block_New_Attempt()
    {
        // Rədd/ləğv edilmiş düzəliş yenidən cəhdə mane olmamalıdır (fail-closed ≠ kilidlənmiş).
        var req = Pending();
        var systemTime = T0.AddMinutes(90);
        req.ApplyManualOverride(Op, T0.AddMinutes(30), systemTime, "birinci düzəliş səbəbi");
        req.RejectOverride(Op2, systemTime.AddMinutes(1), "təsdiqçi rədd etdi burada");

        var second = req.ApplyManualOverride(Op, systemTime.AddMinutes(-20), systemTime.AddMinutes(2), "ikinci düzəliş səbəbi");
        Assert.Same(second, req.Override);
        Assert.True(second.IsEffective);
    }

    [Fact]
    public void Bug3_NonPending_Override_Can_Still_Be_Replaced()
    {
        // Dual-control tələb etməyən (kiçik) düzəliş əvəzlənə bilər — davranış dəyişmir.
        var req = Pending();
        req.ApplyManualOverride(Op, T0.AddMinutes(50), T0.AddMinutes(60), "birinci düzəliş səbəbi");
        var second = req.ApplyManualOverride(Op, T0.AddMinutes(55), T0.AddMinutes(60), "ikinci düzəliş səbəbi");
        Assert.Same(second, req.Override);
    }

    // ═══════════════ BƏND 2 — satış xalı etiraz qərarları audit edilməlidir ═══════════════

    [Fact]
    public async Task Bug2_All_Appeal_Decisions_Are_Audited_With_Real_Tenant_Scope()
    {
        // CLAUDE.md §5: "hər ... etiraz qərarı dəyişilməz audit log-a yazılır".
        // ƏVVƏL: yalnız `Award` yazırdı; `decidedBy` heç yerə düşmürdü.
        var repo = new PointsRepo();
        var audit = new RecordingAudit();
        var uc = new SalesPointsUseCase(repo, new FakeClock(T0, TimeTrustLevel.ServerVerified),
            new CapturingDispatcher(), audit, new TunableSystemLimits());

        var awarded = await uc.AwardAsync(Tenant, Emp, Store, 15);
        var entryId = awarded.Entry!.Id;

        await uc.OpenDisputeAsync(Tenant, entryId, "səbəb ən azı on simvol");
        Assert.Equal(PointsOutcome.Ok,
            (await uc.CorrectAsync(Tenant, entryId, newPoints: 5, Op, "səhv hesablanıb bu")).Outcome);

        var second = await uc.AwardAsync(Tenant, Emp, Store, 20);
        await uc.OpenDisputeAsync(Tenant, second.Entry!.Id, "səbəb ən azı on simvol");
        Assert.Equal(PointsOutcome.Ok,
            (await uc.RejectDisputeAsync(Tenant, second.Entry.Id, Op, "səbəb ən azı on simvol")).Outcome);

        var third = await uc.AwardAsync(Tenant, Emp, Store, 25);
        Assert.Equal(PointsOutcome.Ok,
            (await uc.ReverseAsync(Tenant, third.Entry!.Id, Op, "tam ləğv burada olur")).Outcome);

        Assert.Contains(audit.Actions, a => a.StartsWith("points.dispute.opened:"));
        Assert.Contains(audit.Actions, a => a.StartsWith("points.appeal.corrected:"));
        Assert.Contains(audit.Actions, a => a.StartsWith("points.appeal.rejected:"));
        Assert.Contains(audit.Actions, a => a.StartsWith("points.appeal.reversed:"));

        // Qərar verən audit sətrinin subyektidir — "kim qərar verdi" itmir.
        Assert.Equal(Op, audit.Entries.Single(e => e.Action.StartsWith("points.appeal.corrected:")).SubjectId);

        // Audit sətri REAL tenant-a bağlanır (TenantScope.Root → tenant_id NULL DEYİL).
        Assert.All(audit.Entries, e =>
        {
            Assert.False(e.Scope.IsRoot);
            Assert.Equal(Tenant, e.Scope.TenantId);
        });
    }

    [Fact]
    public async Task Bug2_Correct_Audit_Records_Old_And_New_Value()
    {
        var repo = new PointsRepo();
        var audit = new RecordingAudit();
        var uc = new SalesPointsUseCase(repo, new FakeClock(T0, TimeTrustLevel.ServerVerified),
            new CapturingDispatcher(), audit, new TunableSystemLimits());

        var awarded = await uc.AwardAsync(Tenant, Emp, Store, 15);
        await uc.CorrectAsync(Tenant, awarded.Entry!.Id, newPoints: 5, Op, "səhv hesablanıb bu");

        Assert.Contains(audit.Actions, a => a.EndsWith(":15->5"));
    }

    [Fact]
    public async Task Bug2_Failed_Decision_Writes_No_Audit_Row()
    {
        // Uğursuz qərar audit sətri YARATMAMALIDIR — audit "cəhd" deyil, "baş verən" jurnalıdır.
        var repo = new PointsRepo();
        var audit = new RecordingAudit();
        var uc = new SalesPointsUseCase(repo, new FakeClock(T0, TimeTrustLevel.ServerVerified),
            new CapturingDispatcher(), audit, new TunableSystemLimits());

        var awarded = await uc.AwardAsync(Tenant, Emp, Store, 15);
        // Etiraz açılmayıb → RejectDispute InvalidState qaytarır.
        var r = await uc.RejectDisputeAsync(Tenant, awarded.Entry!.Id, Op, "səbəb ən azı on simvol");

        Assert.Equal(PointsOutcome.InvalidState, r.Outcome);
        Assert.DoesNotContain(audit.Actions, a => a.StartsWith("points.appeal.rejected:"));
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    // `KompasOS.Core.UseCases.LeaveRequest` DTO-su ilə ad toqquşması — aqreqat açıq göstərilir.
    private static Domain.Leaves.LeaveRequest Pending()
    {
        var r = Domain.Leaves.LeaveRequest.Open(Guid.NewGuid(), Tenant, Emp, Store, T0, employeeIsInStore: true);
        r.ClaimReturn(T0.AddMinutes(30));
        r.CollectEvents();
        return r;
    }

    /// <summary>
    /// DB unikal indeksini təqlid edir: `HideFromIdempotencyLookup` SELECT ön-yoxlamasını
    /// "kor" edir (yarış pəncərəsi), INSERT isə yenə də toqquşmanı görür.
    /// </summary>
    private sealed class InMemoryFineRepo : IFineRepository
    {
        public ConcurrentDictionary<Guid, Fine> Saved { get; } = new();
        private readonly ConcurrentDictionary<(Guid Tenant, Guid Key), Fine> _byIdem = new();

        public bool HideFromIdempotencyLookup { get; set; }
        public bool ThrowConcurrentConflict { get; set; }

        public Task<Fine?> GetByIdAsync(Guid fineId, CancellationToken ct = default) =>
            Task.FromResult(Saved.TryGetValue(fineId, out var f) ? f : null);

        public Task<Fine?> FindByIdempotencyKeyAsync(Guid tenantId, Guid idempotencyKey, CancellationToken ct = default)
        {
            if (HideFromIdempotencyLookup)
            {
                // Yarış: birinci SELECT kor qalır, ikincisi (istisnadan sonra) görür.
                HideFromIdempotencyLookup = false;
                return Task.FromResult<Fine?>(null);
            }
            return Task.FromResult(_byIdem.TryGetValue((tenantId, idempotencyKey), out var f) ? f : null);
        }

        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid tenantId, Guid storeId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());

        public Task SaveAsync(Fine fine, CancellationToken ct = default)
        {
            if (ThrowConcurrentConflict)
                throw new ConcurrentVerificationConflictException(
                    "uq_fines_one_live_auto_delay_per_leave", fine.Id, fine.LeaveRequestId);

            if (fine.IdempotencyKey is Guid key && _byIdem.ContainsKey((fine.TenantId, key)))
                throw new DuplicateFineSubmissionException(
                    "uq_fines_manual_camera_idempotency_key", fine.Id, key);

            Saved[fine.Id] = fine;
            if (fine.IdempotencyKey is Guid k) _byIdem[(fine.TenantId, k)] = fine;
            return Task.CompletedTask;
        }
    }

    private sealed class PointsRepo : IPointsEntryRepository
    {
        public ConcurrentDictionary<Guid, PointsEntry> All { get; } = new();
        public Task<PointsEntry?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.TryGetValue(id, out var e) ? e : null);
        public Task SaveAsync(PointsEntry e, CancellationToken ct = default)
        {
            All[e.Id] = e;
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingDispatcher : IDomainEventDispatcher
    {
        public List<IDomainEvent> All { get; } = new();
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
        {
            All.AddRange(events);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        private readonly TimeTrustLevel _trust;
        public FakeClock(DateTimeOffset now, TimeTrustLevel trust) { _now = now; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_now, _trust));
    }

    private sealed record AuditEntry(string Action, Guid? SubjectId, TenantScope Scope);

    private sealed class RecordingAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = new();
        public IEnumerable<string> Actions => Entries.Select(e => e.Action);

        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        {
            Entries.Add(new AuditEntry(action, subjectId, TenantScope.Root));
            return Task.CompletedTask;
        }

        public Task WriteAsync(string action, Guid? subjectId, TenantScope scope, CancellationToken ct = default)
        {
            Entries.Add(new AuditEntry(action, subjectId, scope));
            return Task.CompletedTask;
        }
    }
}
