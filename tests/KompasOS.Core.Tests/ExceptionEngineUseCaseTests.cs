using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Exceptions;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Exceptions;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 3 — <see cref="ExceptionEngineUseCase"/> invariantları:
/// dedupe planlaşdırılmış aşkarlamadan qorunma, Dismiss qeyd MƏCBURİ, Reviewed etmir.</summary>
public class ExceptionEngineUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Reviewer = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Raise_With_Same_Dedupe_Returns_Existing_And_Deduped_Flag()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var first = await uc.RaiseAsync(Tenant, "ANOMALY", Emp, Store, "istisna izahı",
            dedupeKey: "anomaly:2026-03-01:emp");
        Assert.False(first.Deduped);

        var second = await uc.RaiseAsync(Tenant, "ANOMALY", Emp, Store, "istisna izahı",
            dedupeKey: "anomaly:2026-03-01:emp");
        Assert.True(second.Deduped);
        Assert.Equal(first.Record!.Id, second.Record!.Id);
        Assert.Single(repo.All);
    }

    [Fact]
    public async Task Raise_Short_Detail_Blocked()
    {
        var uc = MakeUc(new Repo());
        var r = await uc.RaiseAsync(Tenant, "ANOMALY", Emp, Store, detail: "ab");
        Assert.Equal(ExceptionEngineOutcome.InvalidInput, r.Outcome);
    }

    [Fact]
    public async Task Dismiss_Requires_Note()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var raised = await uc.RaiseAsync(Tenant, "ANOMALY", Emp, Store, "istisna izahı");
        var r = await uc.DismissAsync(Tenant, raised.Record!.Id, Reviewer, "qısa");
        Assert.Equal(ExceptionEngineOutcome.InvalidState, r.Outcome);
    }

    [Fact]
    public async Task MarkReviewed_Without_Note_Succeeds()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var raised = await uc.RaiseAsync(Tenant, "ANOMALY", Emp, Store, "istisna izahı");
        var r = await uc.MarkReviewedAsync(Tenant, raised.Record!.Id, Reviewer);
        Assert.Equal(ExceptionEngineOutcome.Ok, r.Outcome);
        Assert.Equal(ExceptionStatus.Reviewed, r.Record!.Status);
    }

    [Fact]
    public async Task Second_Decision_On_Closed_Blocked()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var raised = await uc.RaiseAsync(Tenant, "ANOMALY", Emp, Store, "istisna izahı");
        await uc.MarkReviewedAsync(Tenant, raised.Record!.Id, Reviewer);
        var r = await uc.DismissAsync(Tenant, raised.Record.Id, Reviewer, "əsassız idi bu");
        Assert.Equal(ExceptionEngineOutcome.InvalidState, r.Outcome);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static ExceptionEngineUseCase MakeUc(Repo repo,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
    {
        return new ExceptionEngineUseCase(repo,
            new StaticClock(T0, trust), new NoopDispatcher(), new NoopAudit(),
            // Y-34: bu sinif dedupe/status məntiqini yoxlayır — hədd və icazə qapıları
            // açıq saxlanılır; onların özləri `ExceptionRuleRegistryTests`-dədir.
            new KompasOS.Core.Domain.Policies.DefaultOnlySystemLimits(),
            TestPermissions.AllowAll());
    }

    private sealed class Repo : IExceptionRepository
    {
        public ConcurrentDictionary<Guid, ExceptionRecord> All { get; } = new();
        private readonly Dictionary<(string, string), Guid> _byDedupe = new();

        public Task<ExceptionRecord?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.TryGetValue(id, out var r) ? r : null);
        public Task<ExceptionRecord?> FindByDedupeKeyAsync(Guid t, string source, string dedupe, CancellationToken ct = default)
        {
            if (_byDedupe.TryGetValue((source, dedupe), out var id) && All.TryGetValue(id, out var r))
                return Task.FromResult<ExceptionRecord?>(r);
            return Task.FromResult<ExceptionRecord?>(null);
        }
        public Task<IReadOnlyList<ExceptionRecord>> ListOpenAsync(Guid t, ExceptionSeverity min, int page, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ExceptionRecord>>(Array.Empty<ExceptionRecord>());
        public Task SaveAsync(ExceptionRecord r, CancellationToken ct = default)
        {
            All[r.Id] = r;
            if (!string.IsNullOrEmpty(r.DedupeKey))
                _byDedupe[(r.Source, r.DedupeKey!)] = r.Id;
            return Task.CompletedTask;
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
