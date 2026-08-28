using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Plugins;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Plugins;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC bölmə 1 — <see cref="PluginManagementUseCase"/> invariantları:
/// imzasız plugin quraşdırılmır; yeni plugin PENDING_APPROVAL doğulur; yalnız Root.
/// </summary>
public class PluginManagementUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Root = new("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly PluginManifest Manifest = new("KompasReport", "1.0.0", "ACME", new[] { "read:audit" });

    [Fact]
    public async Task Install_Blocked_When_No_Permission()
    {
        var uc = MakeUc(new Registry(), new Verifier(true), grantsPermission: false);
        var r = await uc.InstallAsync(Tenant, Root, "C:/pkg.zip", Manifest, "AABB");
        Assert.Equal(PluginOutcome.NotAuthorized, r.Outcome);
    }

    [Fact]
    public async Task Install_Rejects_Unsigned_Package()
    {
        var registry = new Registry();
        var uc = MakeUc(registry, new Verifier(false), grantsPermission: true);
        var r = await uc.InstallAsync(Tenant, Root, "C:/pkg.zip", Manifest, "AABB");
        Assert.Equal(PluginOutcome.SignatureRejected, r.Outcome);
        // Etibarsız paketin yolu bazaya düşmür.
        Assert.Empty(registry.Store);
    }

    [Fact]
    public async Task Install_Born_Pending_Approval()
    {
        var uc = MakeUc(new Registry(), new Verifier(true), grantsPermission: true);
        var r = await uc.InstallAsync(Tenant, Root, "C:/pkg.zip", Manifest, "AABB");
        Assert.Equal(PluginOutcome.Ok, r.Outcome);
        Assert.Equal(PluginStatus.PendingApproval, r.Plugin!.Status);
        Assert.False(r.Plugin.IsEnabled);
    }

    [Fact]
    public async Task Approve_Activates_Plugin()
    {
        var registry = new Registry();
        var uc = MakeUc(registry, new Verifier(true), grantsPermission: true);
        var install = await uc.InstallAsync(Tenant, Root, "C:/pkg.zip", Manifest, "AABB");
        var r = await uc.ApproveAsync(Tenant, Root, install.Plugin!.Id);
        Assert.Equal(PluginOutcome.Ok, r.Outcome);
        Assert.True(r.Plugin!.IsEnabled);
    }

    [Fact]
    public async Task Disable_Then_Approve_Cycles_Status()
    {
        var uc = MakeUc(new Registry(), new Verifier(true), grantsPermission: true);
        var install = await uc.InstallAsync(Tenant, Root, "C:/pkg.zip", Manifest, "AABB");
        await uc.ApproveAsync(Tenant, Root, install.Plugin!.Id);
        var disabled = await uc.DisableAsync(Tenant, Root, install.Plugin.Id);
        Assert.Equal(PluginStatus.Disabled, disabled.Plugin!.Status);
    }

    [Fact]
    public async Task Remove_NotFound_Returns_NotFound()
    {
        var uc = MakeUc(new Registry(), new Verifier(true), grantsPermission: true);
        var r = await uc.RemoveAsync(Tenant, Root, Guid.NewGuid());
        Assert.Equal(PluginOutcome.NotFound, r.Outcome);
    }

    [Fact]
    public async Task Remove_Success_Deletes_From_Registry()
    {
        var registry = new Registry();
        var uc = MakeUc(registry, new Verifier(true), grantsPermission: true);
        var install = await uc.InstallAsync(Tenant, Root, "C:/pkg.zip", Manifest, "AABB");
        var r = await uc.RemoveAsync(Tenant, Root, install.Plugin!.Id);
        Assert.Equal(PluginOutcome.Ok, r.Outcome);
        Assert.Empty(registry.Store);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static PluginManagementUseCase MakeUc(
        Registry registry, Verifier verifier, bool grantsPermission,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
        => new(registry, verifier, new FakePermissions(grantsPermission),
               new StaticClock(T0, trust), new NoopDispatcher(), new NoopAudit());

    private sealed class Registry : IPluginRegistry
    {
        public ConcurrentDictionary<Guid, Plugin> Store { get; } = new();
        public Task<IReadOnlyList<Plugin>> ListAsync(Guid t, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Plugin>>(new List<Plugin>(Store.Values));
        public Task<Plugin?> GetAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult(Store.TryGetValue(id, out var p) ? p : null);
        public Task SaveAsync(Plugin p, CancellationToken ct = default) { Store[p.Id] = p; return Task.CompletedTask; }
        public Task RemoveAsync(Guid t, Guid id, CancellationToken ct = default) { Store.TryRemove(id, out _); return Task.CompletedTask; }
    }

    private sealed class Verifier : IPluginSignatureVerifier
    {
        private readonly bool _ok;
        public Verifier(bool ok) => _ok = ok;
        public Task<PluginSignatureResult> VerifyAsync(string p, PluginManifest m, string s, CancellationToken ct = default)
            => Task.FromResult(new PluginSignatureResult(_ok, "digestABC", _ok ? null : "imza uyğun gəlmir"));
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
