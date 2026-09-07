#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.BreakGlass;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.BreakGlass;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC v2 Faza 5.4 — <see cref="BreakGlassUseCase"/> invariantları:
/// yalnız trustee sorğu verə bilər, aylıq tavan, self-approve qadağası, revoke aktivdə.</summary>
public class BreakGlassUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Root = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid TrusteeA = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid TrusteeB = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Outsider = new("55555555-5555-5555-5555-555555555555");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────────────── REQUEST ─────────────────────────── //

    [Fact]
    public async Task Request_Blocked_When_Not_Trustee()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var r = await uc.RequestGrantAsync(Tenant, Outsider,
            "səbəb ən azı on simvol", approvalWindowMinutes: 30, maxGrantsPerMonth: 2);
        Assert.Equal(BreakGlassOutcome.NotTrustee, r.Outcome);
    }

    [Fact]
    public async Task Request_Blocked_When_Monthly_Cap_Exceeded()
    {
        var repo = new Repo();
        repo.RegisterTrustee(TrusteeA);
        repo.SetApprovedGrantsInMonth(TrusteeA, 2026, 3, count: 2);
        var uc = MakeUc(repo);
        var r = await uc.RequestGrantAsync(Tenant, TrusteeA,
            "səbəb ən azı on simvol", approvalWindowMinutes: 30, maxGrantsPerMonth: 2);
        Assert.Equal(BreakGlassOutcome.MonthlyCapExceeded, r.Outcome);
    }

    [Fact]
    public async Task Request_Rejects_Short_Reason()
    {
        var repo = new Repo();
        repo.RegisterTrustee(TrusteeA);
        var uc = MakeUc(repo);
        var r = await uc.RequestGrantAsync(Tenant, TrusteeA,
            "qısa", approvalWindowMinutes: 30, maxGrantsPerMonth: 2);
        Assert.Equal(BreakGlassOutcome.InvalidReason, r.Outcome);
    }

    [Fact]
    public async Task Request_Creates_Pending_Grant()
    {
        var repo = new Repo();
        repo.RegisterTrustee(TrusteeA);
        var uc = MakeUc(repo);
        var r = await uc.RequestGrantAsync(Tenant, TrusteeA,
            "sistem çökdü Root çatmır", approvalWindowMinutes: 30, maxGrantsPerMonth: 2);
        Assert.Equal(BreakGlassOutcome.Ok, r.Outcome);
        Assert.True(r.Grant!.IsPending);
        Assert.Equal(T0.AddMinutes(30), r.Grant.ApprovalExpiresAt);
    }

    // ─────────────────────────── APPROVE ─────────────────────────── //

    [Fact]
    public async Task Approve_Blocked_By_Self()
    {
        var repo = new Repo();
        repo.RegisterTrustee(TrusteeA);
        var uc = MakeUc(repo);
        var req = await uc.RequestGrantAsync(Tenant, TrusteeA,
            "sistem çökdü Root çatmır", 30, 2);

        // Sorğu verən özü — Domain-də self-approval bloklanır.
        var r = await uc.ApproveGrantAsync(Tenant, req.Grant!.Id, TrusteeA, durationMinutes: 60);
        Assert.Equal(BreakGlassOutcome.InvalidState, r.Outcome);
    }

    [Fact]
    public async Task Approve_By_Other_Trustee_Activates_Grant()
    {
        var repo = new Repo();
        repo.RegisterTrustee(TrusteeA);
        repo.RegisterTrustee(TrusteeB);
        var uc = MakeUc(repo, times: new[] { T0, T0.AddMinutes(5) });
        var req = await uc.RequestGrantAsync(Tenant, TrusteeA,
            "sistem çökdü Root çatmır", 30, 2);
        var r = await uc.ApproveGrantAsync(Tenant, req.Grant!.Id, TrusteeB, durationMinutes: 60);

        Assert.Equal(BreakGlassOutcome.Ok, r.Outcome);
        Assert.Equal(BreakGlassStatus.Active, r.Grant!.Status);
        Assert.Equal(T0.AddMinutes(5 + 60), r.Grant.ExpiresAt);
    }

    [Fact]
    public async Task Approve_Not_Found_Returns_NotFound()
    {
        var repo = new Repo();
        repo.RegisterTrustee(TrusteeB);
        var uc = MakeUc(repo);
        var r = await uc.ApproveGrantAsync(Tenant, Guid.NewGuid(), TrusteeB, 60);
        Assert.Equal(BreakGlassOutcome.NotFound, r.Outcome);
    }

    // ─────────────────────────── REJECT ─────────────────────────── //

    [Fact]
    public async Task Reject_Marks_Grant_Rejected_Not_Expired()
    {
        // «Kim rədd etdi?» sualı yalan cavabla dolmasın deyə Rejected ≠ Expired.
        var repo = new Repo();
        repo.RegisterTrustee(TrusteeA);
        var uc = MakeUc(repo);
        var req = await uc.RequestGrantAsync(Tenant, TrusteeA,
            "sistem çökdü Root çatmır", 30, 2);
        var r = await uc.RejectGrantAsync(Tenant, req.Grant!.Id, TrusteeB, "əsassız cəhd idi burada");
        Assert.Equal(BreakGlassOutcome.Ok, r.Outcome);
        Assert.Equal(BreakGlassStatus.Rejected, r.Grant!.Status);
    }

    // ─────────────────────────── REVOKE ─────────────────────────── //

    [Fact]
    public async Task Revoke_Only_On_Active_Grant()
    {
        // Root qayıdıb aktiv səlahiyyəti vaxtından əvvəl dayandırır.
        var repo = new Repo();
        repo.RegisterTrustee(TrusteeA);
        repo.RegisterTrustee(TrusteeB);
        var uc = MakeUc(repo, times: new[] { T0, T0.AddMinutes(5), T0.AddMinutes(10) });
        var req = await uc.RequestGrantAsync(Tenant, TrusteeA,
            "sistem çökdü Root çatmır", 30, 2);
        await uc.ApproveGrantAsync(Tenant, req.Grant!.Id, TrusteeB, 60);

        var r = await uc.RevokeGrantAsync(Tenant, req.Grant.Id, Root, "Root qayıtdı ondan uzun");
        Assert.Equal(BreakGlassOutcome.Ok, r.Outcome);
        Assert.Equal(BreakGlassStatus.Revoked, r.Grant!.Status);
    }

    [Fact]
    public async Task Revoke_On_Pending_Grant_Returns_InvalidState()
    {
        var repo = new Repo();
        repo.RegisterTrustee(TrusteeA);
        var uc = MakeUc(repo);
        var req = await uc.RequestGrantAsync(Tenant, TrusteeA,
            "sistem çökdü Root çatmır", 30, 2);
        var r = await uc.RevokeGrantAsync(Tenant, req.Grant!.Id, Root, "Root qayıtdı ondan uzun");
        Assert.Equal(BreakGlassOutcome.InvalidState, r.Outcome);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static BreakGlassUseCase MakeUc(Repo repo,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified,
        DateTimeOffset[]? times = null)
    {
        return new BreakGlassUseCase(repo,
            new QueueClock(times ?? new[] { T0 }, trust),
            new NoopDispatcher(), new NoopAudit(), AlwaysAllowPermissions.Instance);
    }

    private sealed class Repo : IBreakGlassRepository
    {
        private readonly ConcurrentDictionary<Guid, BreakGlassGrant> _grants = new();
        private readonly Dictionary<Guid, BreakGlassTrustee> _trustees = new();
        private readonly Dictionary<(Guid, int, int), int> _monthlyCounts = new();

        public void RegisterTrustee(Guid empId) =>
            _trustees[empId] = new BreakGlassTrustee(
                Guid.NewGuid(), Tenant, empId, Root, T0);

        public void SetApprovedGrantsInMonth(Guid empId, int year, int month, int count) =>
            _monthlyCounts[(empId, year, month)] = count;

        public Task<BreakGlassTrustee?> FindActiveTrusteeAsync(Guid tenantId, Guid empId, CancellationToken ct = default) =>
            Task.FromResult(_trustees.TryGetValue(empId, out var t) ? t : null);

        public Task<int> CountApprovedGrantsInMonthAsync(Guid tenantId, Guid empId, int year, int month, CancellationToken ct = default) =>
            Task.FromResult(_monthlyCounts.TryGetValue((empId, year, month), out var c) ? c : 0);

        public Task<BreakGlassGrant?> GetGrantAsync(Guid tenantId, Guid id, CancellationToken ct = default) =>
            Task.FromResult(_grants.TryGetValue(id, out var g) ? g : null);

        public Task<BreakGlassGrant?> FindActiveGrantAsync(Guid tenantId, Guid empId, DateTimeOffset now, CancellationToken ct = default) =>
            Task.FromResult<BreakGlassGrant?>(null);

        public Task SaveGrantAsync(BreakGlassGrant g, CancellationToken ct = default) { _grants[g.Id] = g; return Task.CompletedTask; }
        public Task SaveTrusteeAsync(BreakGlassTrustee t, CancellationToken ct = default) { _trustees[t.EmployeeId] = t; return Task.CompletedTask; }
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
