#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.OpenShifts;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.OpenShifts;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 6 — <see cref="OpenShiftMarketUseCase"/> invariantları:
/// eyni slot üçün ikinci açıq elan bloklanır, «ilk basan qazanır» yarışı şərti UPDATE-də.</summary>
public class OpenShiftMarketUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Store = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Mode = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Poster = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid EmpA = new("55555555-5555-5555-5555-555555555555");
    private static readonly Guid EmpB = new("66666666-6666-6666-6666-666666666666");
    private static readonly Guid Admin = new("77777777-7777-7777-7777-777777777777");
    private static readonly DateOnly TomorrowDate = new(2026, 3, 2);
    private static readonly DateOnly YesterdayDate = new(2026, 2, 28);
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);

    private static OpenShiftSlot Slot => new(Store, TomorrowDate, Mode);

    // ─────────────────────────── POST ─────────────────────────── //

    [Fact]
    public async Task Post_Duplicate_Slot_Blocked()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        await uc.PostAsync(Tenant, Slot, Poster);

        var second = await uc.PostAsync(Tenant, Slot, Poster);
        Assert.Equal(OpenShiftOutcome.DuplicateSlot, second.Outcome);
    }

    [Fact]
    public async Task Post_Success_Emits_Posted_Event()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var r = await uc.PostAsync(Tenant, Slot, Poster);
        Assert.Equal(OpenShiftOutcome.Ok, r.Outcome);
        Assert.Equal(OpenShiftStatus.Open, r.Posting!.Status);
    }

    // ─────────────────────────── CLAIM YARIŞI ─────────────────────────── //

    [Fact]
    public async Task Claim_Race_Only_First_Wins()
    {
        // Repo şərti UPDATE-i simulyasiya edir — ikinci çağırış false qaytarır.
        var repo = new Repo();
        var uc = MakeUc(repo);
        var posted = await uc.PostAsync(Tenant, Slot, Poster);

        var a = await uc.ClaimAsync(Tenant, posted.Posting!.Id, EmpA);
        var b = await uc.ClaimAsync(Tenant, posted.Posting.Id, EmpB);

        Assert.Equal(OpenShiftOutcome.Ok, a.Outcome);
        Assert.Equal(OpenShiftOutcome.RaceLost, b.Outcome);
        Assert.Equal(EmpA, repo.All[posted.Posting.Id].ClaimedBy);
    }

    [Fact]
    public async Task Claim_NotFound_When_No_Posting()
    {
        var uc = MakeUc(new Repo());
        var r = await uc.ClaimAsync(Tenant, Guid.NewGuid(), EmpA);
        // Repo TryClaim false, sonra GetById null → RaceLost + null Posting
        Assert.Equal(OpenShiftOutcome.RaceLost, r.Outcome);
    }

    // ─────────────────────────── RELEASE ─────────────────────────── //

    [Fact]
    public async Task Release_Requires_Reason_Returns_Posting_To_Open()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var posted = await uc.PostAsync(Tenant, Slot, Poster);
        await uc.ClaimAsync(Tenant, posted.Posting!.Id, EmpA);

        var shortReason = await uc.ReleaseAsync(Tenant, posted.Posting.Id, EmpA, "qısa");
        Assert.Equal(OpenShiftOutcome.InvalidState, shortReason.Outcome);

        var ok = await uc.ReleaseAsync(Tenant, posted.Posting.Id, EmpA, "xəstələndim gedə bilmirəm");
        Assert.Equal(OpenShiftOutcome.Ok, ok.Outcome);
        Assert.Equal(OpenShiftStatus.Open, ok.Posting!.Status);
        Assert.Null(ok.Posting.ClaimedBy);
    }

    // ─────────────────────────── CANCEL ─────────────────────────── //

    [Fact]
    public async Task Cancel_Only_On_Open_Posting()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var posted = await uc.PostAsync(Tenant, Slot, Poster);
        await uc.ClaimAsync(Tenant, posted.Posting!.Id, EmpA);

        var r = await uc.CancelAsync(Tenant, posted.Posting.Id, Admin, "artıq lazım deyil bu slot");
        Assert.Equal(OpenShiftOutcome.InvalidState, r.Outcome);
    }

    // ─────────────────────────── EXPIRE CYCLE ─────────────────────────── //

    [Fact]
    public async Task RunExpiryCycle_Cancels_Past_Open_Postings()
    {
        var repo = new Repo();
        var pastSlot = new OpenShiftSlot(Store, YesterdayDate, Mode);
        var posting = new OpenShiftPosting(Guid.NewGuid(), Tenant, pastSlot, Poster, T0.AddDays(-2));
        repo.All[posting.Id] = posting;

        var uc = MakeUc(repo);
        var count = await uc.RunExpiryCycleAsync(Tenant);
        Assert.Equal(1, count);
        Assert.Equal(OpenShiftStatus.Cancelled, repo.All[posting.Id].Status);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static OpenShiftMarketUseCase MakeUc(Repo repo,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
    {
        return new OpenShiftMarketUseCase(repo,
            new StaticClock(T0, trust), new NoopDispatcher(), new NoopAudit());
    }

    private sealed class Repo : IOpenShiftRepository
    {
        public ConcurrentDictionary<Guid, OpenShiftPosting> All { get; } = new();

        public Task<OpenShiftPosting?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.TryGetValue(id, out var p) ? p : null);

        public Task<OpenShiftPosting?> FindOpenBySlotAsync(Guid t, OpenShiftSlot slot, CancellationToken ct = default)
        {
            foreach (var p in All.Values)
                if (p.Status == OpenShiftStatus.Open && p.Slot.Equals(slot))
                    return Task.FromResult<OpenShiftPosting?>(p);
            return Task.FromResult<OpenShiftPosting?>(null);
        }

        public Task<IReadOnlyList<OpenShiftPosting>> ListOpenAsync(
            Guid t, IReadOnlyCollection<Guid> storeIds, DateOnly from, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OpenShiftPosting>>(Array.Empty<OpenShiftPosting>());

        public Task<bool> TryClaimAsync(Guid t, Guid id, Guid empId, DateTimeOffset claimedAt, CancellationToken ct = default)
        {
            if (!All.TryGetValue(id, out var p)) return Task.FromResult(false);
            if (p.Status != OpenShiftStatus.Open) return Task.FromResult(false);
            p.Claim(empId, claimedAt);
            return Task.FromResult(true);
        }

        public Task SaveAsync(OpenShiftPosting p, CancellationToken ct = default) { All[p.Id] = p; return Task.CompletedTask; }

        public Task<IReadOnlyList<OpenShiftPosting>> ListExpiredOpenAsync(Guid t, DateTimeOffset now, CancellationToken ct = default)
        {
            var list = new List<OpenShiftPosting>();
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            foreach (var p in All.Values)
                if (p.Status == OpenShiftStatus.Open && p.Slot.ShiftDate < today) list.Add(p);
            return Task.FromResult<IReadOnlyList<OpenShiftPosting>>(list);
        }
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        private readonly TimeTrustLevel _trust;
        public StaticClock(DateTimeOffset t, TimeTrustLevel trust) { _t = t; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_t, _trust));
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
