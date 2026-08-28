using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Erp;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Domain.Security;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC bölmə 7 — <see cref="ErpConnectionUseCase"/> invariantları:
/// test nəticəsi çağırandan qəbul edilmir (use case özü işlədir); test uğursuzsa aktivləşmir;
/// tipə görə aktivləşdirmə qapısı (HTTP→infobase, FILE→host); rollback test tələb etmir.
/// </summary>
public class ErpConnectionUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Root = new("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Create_Blocked_When_No_Permission()
    {
        var uc = MakeUc(new Repo(), new Tester(ok: true), grantsPermission: false);
        var r = await uc.CreateAsync(Tenant, Root, "s1", ErpConnectorType.Http, "host", 8080, "MyBase", "u", SecretHandle.None, 300);
        Assert.Equal(ErpOutcome.NotAuthorized, r.Outcome);
    }

    [Fact]
    public async Task Create_Http_Without_Infobase_Not_Activatable()
    {
        var uc = MakeUc(new Repo(), new Tester(ok: true), grantsPermission: true);
        var r = await uc.CreateAsync(Tenant, Root, "s1", ErpConnectorType.Http, "host", 8080, infobase: "", "u", SecretHandle.None, 300);
        Assert.Equal(ErpOutcome.NotActivatable, r.Outcome);
    }

    [Fact]
    public async Task Create_File_Without_Host_Not_Activatable()
    {
        var uc = MakeUc(new Repo(), new Tester(ok: true), grantsPermission: true);
        var r = await uc.CreateAsync(Tenant, Root, "s1", ErpConnectorType.FileExchange, host: "", 0, "", "u", SecretHandle.None, 300);
        Assert.Equal(ErpOutcome.NotActivatable, r.Outcome);
    }

    [Fact]
    public async Task Create_Test_Failure_Prevents_Activation()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new Tester(ok: false), grantsPermission: true);
        var r = await uc.CreateAsync(Tenant, Root, "s1", ErpConnectorType.Http, "host", 8080, "MyBase", "u", SecretHandle.None, 300);
        Assert.Equal(ErpOutcome.TestFailed, r.Outcome);
        // Uğursuz test sonrası sətir bazaya YAZILMIR.
        Assert.Empty(repo.Store);
    }

    [Fact]
    public async Task Create_Test_Success_Activates()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new Tester(ok: true), grantsPermission: true);
        var r = await uc.CreateAsync(Tenant, Root, "s1", ErpConnectorType.Http, "host", 8080, "MyBase", "u", SecretHandle.None, 300);
        Assert.Equal(ErpOutcome.Ok, r.Outcome);
        Assert.Equal(ErpServerStatus.Active, r.Server!.Status);
        Assert.Single(repo.Store);
    }

    [Fact]
    public async Task Update_Failed_Test_Blocks_Save()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new Tester(ok: true), grantsPermission: true);
        var created = await uc.CreateAsync(Tenant, Root, "s1", ErpConnectorType.Http, "host", 8080, "MyBase", "u", SecretHandle.None, 300);
        // İndi tester rejimini fail-ə çeviririk.
        var uc2 = MakeUc(repo, new Tester(ok: false), grantsPermission: true);
        var r = await uc2.UpdateAsync(Tenant, Root, created.Server!.Id, "s1", ErpConnectorType.Http, "host2", 8080, "MyBase", "u", SecretHandle.None, 300);
        Assert.Equal(ErpOutcome.TestFailed, r.Outcome);
    }

    [Fact]
    public async Task Rollback_No_Backup_Returns_NotFound()
    {
        var uc = MakeUc(new Repo(), new Tester(ok: true), grantsPermission: true);
        var r = await uc.RollbackAsync(Tenant, Root, Guid.NewGuid());
        Assert.Equal(ErpOutcome.NotFound, r.Outcome);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static ErpConnectionUseCase MakeUc(
        Repo repo, Tester tester, bool grantsPermission,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
        => new(repo, tester, new FakePermissions(grantsPermission),
               new StaticClock(T0, trust), new NoopDispatcher(), new NoopAudit());

    private sealed class Repo : IErpServerRepository
    {
        public ConcurrentDictionary<Guid, ErpServer> Store { get; } = new();
        public Task<IReadOnlyList<ErpServer>> ListAsync(Guid t, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ErpServer>>(new List<ErpServer>(Store.Values));
        public Task<ErpServer?> GetAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult(Store.TryGetValue(id, out var s) ? s : null);
        public Task SaveAsync(ErpServer s, CancellationToken ct = default) { Store[s.Id] = s; return Task.CompletedTask; }
        public Task BackupAsync(Guid t, Guid id, CancellationToken ct = default) => Task.CompletedTask;
        public Task<ErpServer?> RestoreLastBackupAsync(Guid t, Guid id, Guid a, DateTimeOffset at, CancellationToken ct = default) => Task.FromResult<ErpServer?>(null);
    }

    private sealed class Tester : IErpConnectionTester
    {
        private readonly bool _ok;
        public Tester(bool ok) => _ok = ok;
        public Task<ErpConnectionTestResult> TestAsync(ErpServer d, CancellationToken ct = default)
            => Task.FromResult(new ErpConnectionTestResult(_ok, _ok ? "ok" : "bağlantı yoxdur"));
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

    private sealed class NoopDispatcher : IDomainEventDispatcher
    { public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> e, CancellationToken ct = default) => Task.CompletedTask; }
    private sealed class NoopAudit : IAuditLog
    { public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask; }
}
