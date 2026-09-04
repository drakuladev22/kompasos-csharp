using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Audit;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC bölmə 8 — AuditQueryUseCase: səlahiyyət, tavan, «baxış özü audit-lənir».</summary>
public class AuditQueryUseCaseTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    // Wave 7: SearchAsync tenant scope qəbul edir — audit sətri tenant-a bağlanır.
#pragma warning disable CS0618 // test bootstrap
    private static readonly TenantScope Scope = TenantScope.ForTests(Guid.NewGuid());
#pragma warning restore CS0618
    private static readonly DateTimeOffset T0 = new(2026, 5, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Denies_When_No_Permission()
    {
        var uc = new AuditQueryUseCase(new StubReader(), new StubAudit(), new StubClock(T0), new StubPerms(false));
        var r = await uc.SearchAsync(Scope, Actor);
        Assert.Equal(AuditQueryOutcome.Denied, r.Outcome);
        Assert.Null(r.Page);
    }

    [Fact]
    public async Task Returns_UntrustedClock_When_Clock_Is_Not_Verified()
    {
        var uc = new AuditQueryUseCase(new StubReader(), new StubAudit(),
            new StubClock(T0, TimeTrustLevel.Untrusted), new StubPerms(true));
        var r = await uc.SearchAsync(Scope, Actor);
        Assert.Equal(AuditQueryOutcome.UntrustedClock, r.Outcome);
    }

    [Fact]
    public async Task Limit_Is_Clamped_To_Max_Page_Size()
    {
        var reader = new StubReader();
        var uc = new AuditQueryUseCase(reader, new StubAudit(), new StubClock(T0), new StubPerms(true));
        var r = await uc.SearchAsync(Scope, Actor,
            filters: new AuditFilter(Limit: 100_000),
            maxPageSizeOverride: 200);
        Assert.Equal(AuditQueryOutcome.Ok, r.Outcome);
        Assert.Equal(200, r.Page!.Filters.Limit);
    }

    [Fact]
    public async Task Negative_Offset_Is_Normalized_To_Zero()
    {
        var uc = new AuditQueryUseCase(new StubReader(), new StubAudit(), new StubClock(T0), new StubPerms(true));
        var r = await uc.SearchAsync(Scope, Actor, new AuditFilter(Limit: 10, Offset: -5));
        Assert.Equal(0, r.Page!.Filters.Offset);
    }

    [Fact]
    public async Task View_Itself_Is_Audited()
    {
        var audit = new StubAudit();
        var uc = new AuditQueryUseCase(new StubReader(), audit, new StubClock(T0), new StubPerms(true));
        await uc.SearchAsync(Scope, Actor);
        Assert.Contains(audit.Entries, e => e.Action.StartsWith("AUDIT_LOG_VIEWED"));
    }

    [Fact]
    public async Task HasMore_True_When_Offset_Plus_Count_Below_Total()
    {
        var reader = new StubReader(total: 500,
            entries: Enumerable.Range(0, 50).Select(i => MakeEntry(i)).ToList());
        var uc = new AuditQueryUseCase(reader, new StubAudit(), new StubClock(T0), new StubPerms(true));
        var r = await uc.SearchAsync(Scope, Actor, new AuditFilter(Limit: 50, Offset: 0));
        Assert.True(r.Page!.HasMore);
    }

    [Fact]
    public async Task Available_Actions_Empty_When_Denied()
    {
        var uc = new AuditQueryUseCase(
            new StubReader(actions: new[] { "PIN_OK", "FINE_ISSUED" }),
            new StubAudit(), new StubClock(T0), new StubPerms(false));
        var actions = await uc.AvailableActionsAsync(Scope, Actor);
        Assert.Empty(actions);
    }

    /// <summary>
    /// Y-05 REQRESSIYA: tenant-siz overload-lar BLOKLANIB. Bu test sınsa, kimsə audit
    /// oxusunu yenidən kirayəçi kontekstsiz çağıra bilən hala qaytarıb.
    /// </summary>
    [Fact]
    public async Task Y05_Tenantless_AvailableActions_Overload_Throws()
    {
        var uc = new AuditQueryUseCase(
            new StubReader(actions: new[] { "PIN_OK" }),
            new StubAudit(), new StubClock(T0), new StubPerms(true));
#pragma warning disable CS0618 // bloklanmış imzanın MƏHZ bloklu qaldığını yoxlayırıq
        await Assert.ThrowsAsync<InvalidOperationException>(() => uc.AvailableActionsAsync(Actor));
#pragma warning restore CS0618
    }

    [Fact]
    public void AuditFilter_Normalized_Returns_Same_When_Already_Valid()
    {
        var f = new AuditFilter(Limit: 50, Offset: 0);
        Assert.Same(f, f.Normalized(500));
    }

    private static AuditEntry MakeEntry(int i) => new(
        EntryId: i,
        OccurredAt: T0.AddSeconds(i),
        ActorId: Actor,
        ActorName: "Test",
        Action: "PIN_OK",
        EntityType: "employees",
        EntityId: null,
        Reason: null,
        BeforeStateJson: null,
        AfterStateJson: null,
        MachineName: null,
        AppVersion: null);

    private sealed class StubReader : IAuditLogReader
    {
        private readonly IReadOnlyList<AuditEntry> _entries;
        private readonly int _total;
        private readonly IReadOnlyList<string> _actions;

        public StubReader(IReadOnlyList<AuditEntry>? entries = null, int? total = null,
            IReadOnlyList<string>? actions = null)
        {
            _entries = entries ?? Array.Empty<AuditEntry>();
            _total = total ?? _entries.Count;
            _actions = actions ?? Array.Empty<string>();
        }

        public Task<(IReadOnlyList<AuditEntry> Entries, int Total)> QueryPageAsync(
            AuditFilter filters, CancellationToken ct = default) =>
            Task.FromResult((_entries, _total));

        public Task<IReadOnlyList<string>> DistinctActionsAsync(CancellationToken ct = default) =>
            Task.FromResult(_actions);
    }

    private sealed class StubClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        private readonly TimeTrustLevel _trust;
        public StubClock(DateTimeOffset now, TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
        { _now = now; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_now, _trust));
    }

    private sealed class StubAudit : IAuditLog
    {
        public List<(string Action, Guid? Subject)> Entries { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        { Entries.Add((action, subjectId)); return Task.CompletedTask; }
    }

    private sealed class StubPerms : IPermissionService
    {
        private readonly bool _allow;
        public StubPerms(bool allow) => _allow = allow;
        public Task<bool> HasPermissionAsync(Guid userId, string key, CancellationToken ct = default) =>
            Task.FromResult(_allow);
        public Task<bool> CanGrantAsync(Guid actor, Guid target, string key, CancellationToken ct = default) =>
            Task.FromResult(false);
        public Task GrantPermissionAsync(Guid actor, Guid target, string key, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actor, Guid target, string key, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
