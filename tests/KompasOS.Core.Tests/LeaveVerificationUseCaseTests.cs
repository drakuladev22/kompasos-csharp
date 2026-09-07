#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Application.Leaves;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC bölmə 1, 4 — <see cref="LeaveVerificationUseCase"/> 3-STEP axını invariantları:
/// UntrustedClock bloklanır, STEP 1 mağazada olmasa bloklanır, təkrar STEP 1 açıq icazə ilə bloklanır,
/// M-3 cərimə bazası server vaxtı deyil, faktiki qayıdış anıdır.</summary>
public class LeaveVerificationUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Op = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────────────── STEP 1 ─────────────────────────── //

    [Fact]
    public async Task Step1_Untrusted_Clock_Blocks()
    {
        var uc = MakeUc(TimeTrustLevel.Untrusted);
        var r = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true);
        Assert.Equal(LeaveVerificationOutcome.UntrustedClock, r.Outcome);
    }

    [Fact]
    public async Task Step1_Not_In_Store_Blocks()
    {
        var uc = MakeUc();
        var r = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: false);
        Assert.Equal(LeaveVerificationOutcome.NotInStore, r.Outcome);
    }

    [Fact]
    public async Task Step1_Success_Creates_Outside_LeaveRequest()
    {
        var repo = new InMemoryRepo();
        var uc = MakeUc(repo: repo);
        var r = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        Assert.Equal(LeaveVerificationOutcome.Ok, r.Outcome);
        Assert.Equal(LeaveStatus.Outside, r.Request!.Status);
        Assert.Single(repo.All);
    }

    [Fact]
    public async Task Step1_Second_Call_With_Open_Request_Returns_AlreadyOpen()
    {
        // STEP 1-in təkrarlanmasını AÇIQ icazə blokladı.
        var repo = new InMemoryRepo();
        var uc = MakeUc(repo: repo);
        await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true);
        var second = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true);
        Assert.Equal(LeaveVerificationOutcome.AlreadyOpen, second.Outcome);
        Assert.Single(repo.All);   // yenisi yaradılmır
    }

    // ─────────────────────────── STEP 2 ─────────────────────────── //

    [Fact]
    public async Task Step2_Without_Open_Leave_Returns_NotFound()
    {
        var uc = MakeUc();
        var r = await uc.ClaimReturnAsync(Tenant, Emp);
        Assert.Equal(LeaveVerificationOutcome.NotFound, r.Outcome);
    }

    [Fact]
    public async Task Step2_Marks_Leave_As_PendingReturnVerification()
    {
        var repo = new InMemoryRepo();
        var uc = MakeUc(repo: repo, times: new[] { T0, T0.AddMinutes(30) });
        await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true);
        var r = await uc.ClaimReturnAsync(Tenant, Emp);
        Assert.Equal(LeaveVerificationOutcome.Ok, r.Outcome);
        Assert.Equal(LeaveStatus.PendingReturnVerification, r.Request!.Status);
        Assert.Equal(T0.AddMinutes(30), r.Request.ReturnClaimedTime);
    }

    // ─────────────────────────── STEP 3A (M-3) ─────────────────────────── //

    [Fact]
    public async Task Step3_Uses_ClaimedTime_Not_Verified_Time_For_Penalty()
    {
        // M-3 KRİTİK: 60 dəq icazə, işçi 90 dəq sonra qayıtdı (STEP 2), operator 120 dəq sonra kliklədi.
        // Cərimə 90-a görə hesablanır (30 dəq gecikmə), 120-yə görə YOX.
        var repo = new InMemoryRepo();
        var uc = MakeUc(repo: repo,
            times: new[] { T0, T0.AddMinutes(90), T0.AddMinutes(120) });
        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);
        var r = await uc.VerifyReturnAsync(Tenant, opened.Request!.Id, Op);

        Assert.Equal(LeaveVerificationOutcome.Ok, r.Outcome);
        Assert.True(r.Penalty!.Value.IsLate);
        Assert.Equal(30, r.Penalty.Value.DelayMinutes);   // 90 - 60 = 30, operator klikinin 120-si TƏSİR ETMİR
    }

    [Fact]
    public async Task Step3_On_Missing_Leave_Returns_NotFound()
    {
        var uc = MakeUc();
        var r = await uc.VerifyReturnAsync(Tenant, Guid.NewGuid(), Op);
        Assert.Equal(LeaveVerificationOutcome.NotFound, r.Outcome);
    }

    [Fact]
    public async Task Step3_Explicit_ActualReturnTime_Overrides_Chain()
    {
        var repo = new InMemoryRepo();
        // Təsdiq vaxtı 120 → 60-a endirildi ki, açıq vaxtla (45) delta 15 dəq olsun,
        // yəni 30 dəqiqəlik dual-control həddindən AŞAĞI. Əvvəlki 75 dəqiqəlik delta
        // dual-control bypass-ını sabitləşdirirdi (bax `LeaveRequestTests`-dəki qeyd).
        // Testin əsl mövzusu — «açıq vaxt zənciri əvəz edir» — dəyişmir.
        var uc = MakeUc(repo: repo,
            times: new[] { T0, T0.AddMinutes(90), T0.AddMinutes(60) });
        var opened = await uc.OpenLeaveAsync(Tenant, Emp, Store, employeeIsInStore: true, leaveTypeId: StubLeaveTypeCatalog.OfMinutes(60));
        await uc.ClaimReturnAsync(Tenant, Emp);
        var r = await uc.VerifyReturnAsync(Tenant, opened.Request!.Id, Op,
            explicitActualReturnTime: T0.AddMinutes(45));
        Assert.Equal(0, r.Penalty!.Value.DelayMinutes);   // 45 < 60 tolerantlıq
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static LeaveVerificationUseCase MakeUc(
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified,
        InMemoryRepo? repo = null, DateTimeOffset[]? times = null)
    {
        var clock = new QueueClock(times ?? new[] { T0 }, trust);
        return new LeaveVerificationUseCase(
            repo ?? new InMemoryRepo(),
            clock,
            new NoopDispatcher(),
            new NoopAudit(),
            new KompasOS.Core.UseCases.FineIssuanceUseCase(
                new StubFineRepo(), new NoopDispatcher(), clock, new NoopAudit(),
                TestPermissions.AllowAll()),
            // BR-002 defoltu (DELAY_FINE_RATE_PER_MINUTE = 0.00) → pul cəriməsi yaranmır;
            // bu testlər gecikmə DƏQİQƏLƏRİNİ yoxlayır, cərimə axını FineOnDelay testlərindədir.
            new KompasOS.Core.Domain.Policies.DefaultOnlySystemLimits(),
            // Səlahiyyət qapısı burada mövzu deyil — onun öz testləri
            // `LeaveVerificationPermissionGateTests`-dədir.
            TestPermissions.AllowAll(),
            TestLeaveQuotas.Unlimited, new StubLeaveTypeCatalog());
    }

    private sealed class StubFineRepo : IFineRepository
    {
        public Task<KompasOS.Core.Domain.Fines.Fine?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult<KompasOS.Core.Domain.Fines.Fine?>(null);
        public Task<KompasOS.Core.Domain.Fines.Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default)
            => Task.FromResult<KompasOS.Core.Domain.Fines.Fine?>(null);
        public Task<IReadOnlyList<KompasOS.Core.Domain.Fines.Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<KompasOS.Core.Domain.Fines.Fine>>(Array.Empty<KompasOS.Core.Domain.Fines.Fine>());
        public Task SaveAsync(KompasOS.Core.Domain.Fines.Fine f, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class InMemoryRepo : ILeaveRequestRepository
    {
        public ConcurrentDictionary<Guid, LeaveRequest> All { get; } = new();

        public Task<LeaveRequest?> GetOpenForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
        {
            foreach (var r in All.Values)
                if (r.TenantId == tenantId && r.EmployeeId == employeeId && r.Status.IsOpen())
                    return Task.FromResult<LeaveRequest?>(r);
            return Task.FromResult<LeaveRequest?>(null);
        }
        public Task<LeaveRequest?> GetOpenForEmployeeForUpdateAsync(Guid t, Guid e, CancellationToken ct = default)
            => GetOpenForEmployeeAsync(t, e, ct);
        public Task<LeaveRequest?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct = default)
            => Task.FromResult(All.TryGetValue(id, out var r) ? r : null);
        public Task<IReadOnlyList<LeaveRequest>> ListPendingVerificationAsync(
            Guid tenantId, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<LeaveRequest>>(Array.Empty<LeaveRequest>());
        public Task SaveAsync(LeaveRequest r, CancellationToken ct = default) { All[r.Id] = r; return Task.CompletedTask; }
    }

    private sealed class QueueClock : IServerClock
    {
        private readonly Queue<DateTimeOffset> _times;
        private readonly TimeTrustLevel _trust;
        public QueueClock(DateTimeOffset[] times, TimeTrustLevel trust)
        {
            _times = new Queue<DateTimeOffset>(times);
            _trust = trust;
        }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
        {
            var t = _times.Count > 0 ? _times.Dequeue() : T0;
            return Task.FromResult((t, _trust));
        }
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}
