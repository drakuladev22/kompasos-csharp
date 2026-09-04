// Wave 13 D9 pattern: bu regression test suite qəsdən köhnə (obsolete) overload-ları
// çağırır ki, backward-compat kontraktı sınansın. Yeni store-scoped overload
// üçün ayrıca SalesPointsStoreScopeTests.cs suite-i var.
#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.SalesPoints;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.SalesPoints;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC bölmə 6 — <see cref="SalesPointsUseCase"/> invariantları:
/// müsbət xal, 72-saat pəncərəsi, Correct 0 → Reverse, Reverse Points-i saxlayır.</summary>
public class SalesPointsUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Admin = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Award_Zero_Or_Negative_Blocked()
    {
        var uc = MakeUc(new Repo());
        var r1 = await uc.AwardAsync(Tenant, Emp, Store, 0);
        var r2 = await uc.AwardAsync(Tenant, Emp, Store, -5);
        Assert.Equal(PointsOutcome.InvalidPoints, r1.Outcome);
        Assert.Equal(PointsOutcome.InvalidPoints, r2.Outcome);
    }

    [Fact]
    public async Task Award_Unassigned_Confidence_Blocked()
    {
        var uc = MakeUc(new Repo());
        var r = await uc.AwardAsync(Tenant, Emp, Store, 10, MatchConfidence.Unassigned);
        Assert.Equal(PointsOutcome.InvalidInput, r.Outcome);
    }

    [Fact]
    public async Task Award_Success_Creates_Active_Entry()
    {
        var uc = MakeUc(new Repo());
        var r = await uc.AwardAsync(Tenant, Emp, Store, 15);
        Assert.Equal(PointsOutcome.Ok, r.Outcome);
        Assert.Equal(PointsEntryStatus.Active, r.Entry!.Status);
    }

    [Fact]
    public async Task OpenDispute_And_Correct_Yields_Approved_Appeal()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var a = await uc.AwardAsync(Tenant, Emp, Store, 15);
        await uc.OpenDisputeAsync(Tenant, a.Entry!.Id, "səbəb ən azı on simvol");

        var r = await uc.CorrectAsync(Tenant, a.Entry.Id, newPoints: 5, Admin, "səhv hesablanıb bu");
        Assert.Equal(PointsOutcome.Ok, r.Outcome);
        Assert.Equal(PointsEntryStatus.Corrected, r.Entry!.Status);
        Assert.Equal(PointsAppealStatus.Approved, r.Entry.AppealStatus);
    }

    [Fact]
    public async Task Correct_Zero_Redirects_To_Reverse()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var a = await uc.AwardAsync(Tenant, Emp, Store, 15);
        var r = await uc.CorrectAsync(Tenant, a.Entry!.Id, newPoints: 0, Admin, "səhv hesablanıb bu");
        Assert.Equal(PointsOutcome.InvalidState, r.Outcome);
    }

    [Fact]
    public async Task Reverse_Keeps_Points_For_Audit_But_Zeroes_Effective()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var a = await uc.AwardAsync(Tenant, Emp, Store, 15);
        var r = await uc.ReverseAsync(Tenant, a.Entry!.Id, Admin, "tam ləğv burada olur");
        Assert.Equal(PointsOutcome.Ok, r.Outcome);
        Assert.Equal(PointsEntryStatus.Reversed, r.Entry!.Status);
        Assert.Equal(15, r.Entry.Points);   // audit üçün saxlanılır
        Assert.Equal(0, r.Entry.EffectivePoints);
    }

    [Fact]
    public async Task RejectDispute_Requires_Existing_Dispute()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var a = await uc.AwardAsync(Tenant, Emp, Store, 15);
        var r = await uc.RejectDisputeAsync(Tenant, a.Entry!.Id, Admin, "səbəb ən azı on simvol");
        Assert.Equal(PointsOutcome.InvalidState, r.Outcome);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static SalesPointsUseCase MakeUc(Repo repo,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified,
        KompasOS.Core.Domain.Policies.ISystemLimits? limits = null)
    {
        return new SalesPointsUseCase(repo,
            new StaticClock(T0, trust), new NoopDispatcher(), new NoopAudit(),
            limits ?? new TunableSystemLimits());
    }

    private sealed class Repo : IPointsEntryRepository
    {
        public ConcurrentDictionary<Guid, PointsEntry> All { get; } = new();
        public Task<PointsEntry?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.TryGetValue(id, out var e) ? e : null);
        public Task SaveAsync(PointsEntry e, CancellationToken ct = default) { All[e.Id] = e; return Task.CompletedTask; }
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
