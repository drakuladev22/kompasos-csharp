#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Offboarding;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Offboarding;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC v2 Faza 3.4 — <see cref="OffboardingChecklistUseCase"/> invariantları:
/// ikinci açıq bloklanır, Complete blok bəndlər həll olunanda mümkündür.</summary>
public class OffboardingChecklistUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Hr = new("33333333-3333-3333-3333-333333333333");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Create_Second_When_Already_Open_Returns_Existing()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var items = MakeItems(Guid.NewGuid());
        var first = await uc.CreateAsync(Tenant, Emp, Hr, items);
        repo.OpenForEmployee = first.Checklist;

        var second = await uc.CreateAsync(Tenant, Emp, Hr, items);
        Assert.Equal(OffboardingOutcome.AlreadyOpen, second.Outcome);
        Assert.Same(first.Checklist, second.Checklist);
    }

    [Fact]
    public async Task Complete_Blocked_By_Unanswered_Items()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var id = Guid.NewGuid();
        var c = await uc.CreateAsync(Tenant, Emp, Hr, MakeItems(id));

        var r = await uc.CompleteAsync(Tenant, c.Checklist!.Id, Hr);
        Assert.Equal(OffboardingOutcome.BlockingItemsRemain, r.Outcome);
    }

    [Fact]
    public async Task Complete_Succeeds_When_All_Passed()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var checklistId = Guid.NewGuid();
        var c = await uc.CreateAsync(Tenant, Emp, Hr, MakeItems(checklistId));

        foreach (var i in c.Checklist!.Items)
            await uc.AnswerItemAsync(Tenant, c.Checklist.Id, i.Id, passed: true);

        var r = await uc.CompleteAsync(Tenant, c.Checklist.Id, Hr);
        Assert.Equal(OffboardingOutcome.Ok, r.Outcome);
        Assert.Equal(OffboardingStatus.Completed, r.Checklist!.Status);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static OffboardingChecklistUseCase MakeUc(Repo repo,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
    {
        return new OffboardingChecklistUseCase(repo,
            new StaticClock(T0, trust), new NoopDispatcher(), new NoopAudit());
    }

    private static OffboardingChecklistItem[] MakeItems(Guid checklistId) => new[]
    {
        new OffboardingChecklistItem(Guid.NewGuid(), Tenant, checklistId, 1,
            ChecklistItemCategory.Equipment, "noutbuk geri", T0, T0, isBlocking: true),
        new OffboardingChecklistItem(Guid.NewGuid(), Tenant, checklistId, 2,
            ChecklistItemCategory.Settlement, "haqq-hesab bağlandı", T0, T0, isBlocking: true),
    };

    private sealed class Repo : IOffboardingChecklistRepository
    {
        public ConcurrentDictionary<Guid, EmployeeOffboardingChecklist> All { get; } = new();
        public EmployeeOffboardingChecklist? OpenForEmployee { get; set; }

        public Task<EmployeeOffboardingChecklist?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.TryGetValue(id, out var c) ? c : null);
        public Task<EmployeeOffboardingChecklist?> FindOpenForEmployeeAsync(Guid t, Guid e, CancellationToken ct = default) =>
            Task.FromResult(OpenForEmployee);
        public Task SaveAsync(EmployeeOffboardingChecklist c, CancellationToken ct = default) { All[c.Id] = c; return Task.CompletedTask; }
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
