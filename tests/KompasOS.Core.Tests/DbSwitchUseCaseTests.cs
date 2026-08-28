using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Infrastructure;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Infrastructure;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC bölmə 2 — <see cref="DbSwitchUseCase"/> invariantları:
/// yalnız Root; checksum uyğunsuzluğu → rollback; bufer boşalmasa keçid başlamır;
/// read-only rejim hər halda açılır; qismən uğur STATUSU MÖVCUD DEYİL.
/// </summary>
public class DbSwitchUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Root = new("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DbEndpoint Cloud = new(Guid.NewGuid(), Tenant, DbEndpointKind.Cloud, "Supabase Prod", "postgres://***@cloud", true, T0);
    private static readonly DbEndpoint Local = new(Guid.NewGuid(), Tenant, DbEndpointKind.PrivateServer, "Office PG", "postgres://***@local", false, T0);

    [Fact]
    public async Task Execute_Denied_Without_Permission()
    {
        var uc = MakeUc(grantsPermission: false, checksumsMatch: true);
        var plan = MigrationPlan.Create(Cloud, Local, 30, 60);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => uc.ExecuteAsync(Tenant, Root, plan));
    }

    [Fact]
    public async Task Execute_Success_Completes_All_Phases()
    {
        var readOnly = new ReadOnly();
        var uc = MakeUc(grantsPermission: true, checksumsMatch: true, readOnly: readOnly);
        var plan = MigrationPlan.Create(Cloud, Local, 30, 60);
        var report = await uc.ExecuteAsync(Tenant, Root, plan);
        Assert.Equal(MigrationStatus.Completed, report.Status);
        Assert.Equal(7, report.CompletedPhases.Count);
        Assert.True(report.BufferFlushed);
        Assert.Equal(Local, report.ActiveTargetAfter);
        Assert.True(readOnly.EnteredThenLeft);
    }

    [Fact]
    public async Task Execute_Checksum_Mismatch_Triggers_Rollback()
    {
        var uc = MakeUc(grantsPermission: true, checksumsMatch: false);
        var plan = MigrationPlan.Create(Cloud, Local, 30, 60);
        var report = await uc.ExecuteAsync(Tenant, Root, plan);
        Assert.Equal(MigrationStatus.RolledBack, report.Status);
        Assert.Equal(Cloud, report.ActiveTargetAfter);   // «Qismən uğur» statusu YOXDUR.
    }

    [Fact]
    public async Task Execute_Buffer_Cannot_Flush_Triggers_Rollback()
    {
        var uc = MakeUc(grantsPermission: true, checksumsMatch: true, drainRemaining: 3);
        var plan = MigrationPlan.Create(Cloud, Local, 30, 60);
        var report = await uc.ExecuteAsync(Tenant, Root, plan);
        Assert.Equal(MigrationStatus.RolledBack, report.Status);
        Assert.False(report.BufferFlushed);
    }

    [Fact]
    public async Task Execute_Migrator_Exception_Triggers_Rollback()
    {
        var uc = MakeUc(grantsPermission: true, checksumsMatch: true, copyThrows: true);
        var plan = MigrationPlan.Create(Cloud, Local, 30, 60);
        var report = await uc.ExecuteAsync(Tenant, Root, plan);
        Assert.Equal(MigrationStatus.RolledBack, report.Status);
    }

    [Fact]
    public async Task Preflight_Reports_Pending_Buffer_Warning()
    {
        var uc = MakeUc(grantsPermission: true, checksumsMatch: true, pendingCount: 5);
        var plan = MigrationPlan.Create(Cloud, Local, 30, 60);
        var warnings = await uc.PreflightAsync(Tenant, Root, plan);
        Assert.NotEmpty(warnings);
    }

    [Fact]
    public void Plan_Rejects_Same_Source_And_Destination()
    {
        Assert.Throws<InvalidOperationException>(() => MigrationPlan.Create(Cloud, Cloud, 30, 60));
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static DbSwitchUseCase MakeUc(
        bool grantsPermission, bool checksumsMatch, ReadOnly? readOnly = null,
        int drainRemaining = 0, bool copyThrows = false, int pendingCount = 0)
        => new(
            readOnly ?? new ReadOnly(),
            new Buffer(pendingCount, drainRemaining),
            new Migrator(checksumsMatch, copyThrows),
            new EventLog(),
            new FakePermissions(grantsPermission),
            new StaticClock(T0, TimeTrustLevel.ServerVerified),
            new NoopAudit());

    private sealed class ReadOnly : IReadOnlyModeController
    {
        private bool _entered;
        private bool _left;
        public bool EnteredThenLeft => _entered && _left;
        public Task<bool> IsReadOnlyAsync(Guid t, CancellationToken ct = default) => Task.FromResult(false);
        public Task EnterReadOnlyAsync(Guid t, string r, CancellationToken ct = default) { _entered = true; return Task.CompletedTask; }
        public Task LeaveReadOnlyAsync(Guid t, CancellationToken ct = default) { _left = true; return Task.CompletedTask; }
    }

    private sealed class Buffer : IOfflineBufferDrain
    {
        private readonly int _pending;
        private readonly int _remaining;
        public Buffer(int pending, int remaining) { _pending = pending; _remaining = remaining; }
        public Task<int> PendingCountAsync(Guid t, CancellationToken ct = default) => Task.FromResult(_pending);
        public Task<int> FlushAsync(Guid t, CancellationToken ct = default) => Task.FromResult(_remaining);
    }

    private sealed class Migrator : IDatabaseMigrator
    {
        private readonly bool _match;
        private readonly bool _copyThrows;
        private int _checksumCalls;
        public Migrator(bool match, bool copyThrows) { _match = match; _copyThrows = copyThrows; }
        public Task<string> ChecksumAsync(DbEndpoint e, CancellationToken ct = default)
        {
            var v = _match ? "SAME" : (++_checksumCalls == 1 ? "A" : "B");
            return Task.FromResult(v);
        }
        public Task CopyAsync(DbEndpoint s, DbEndpoint d, CancellationToken ct = default)
        { if (_copyThrows) throw new InvalidOperationException("copy fail"); return Task.CompletedTask; }
        public Task SwitchActiveAsync(DbEndpoint d, CancellationToken ct = default) => Task.CompletedTask;
        public Task RollbackAsync(DbEndpoint s, string r, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class EventLog : IMigrationEventLog
    {
        public Task<Guid> StartAsync(Guid t, Guid a, DbEndpoint s, DbEndpoint d, DateTimeOffset w, CancellationToken ct = default)
            => Task.FromResult(Guid.NewGuid());
        public Task FinishAsync(Guid e, MigrationStatus st, ChecksumPair? c, bool bf, bool rb, string? rr, DateTimeOffset we, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<IReadOnlyList<MigrationEventRow>> HistoryAsync(Guid t, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<MigrationEventRow>>(Array.Empty<MigrationEventRow>());
    }

    private sealed class FakePermissions : IPermissionService
    {
        private readonly bool _grant;
        public FakePermissions(bool grant) => _grant = grant;
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(_grant);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(_grant);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t; private readonly TimeTrustLevel _tr;
        public StaticClock(DateTimeOffset t, TimeTrustLevel tr) { _t = t; _tr = tr; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) => Task.FromResult((_t, _tr));
    }

    private sealed class NoopAudit : IAuditLog
    { public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask; }
}
