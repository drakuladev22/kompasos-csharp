using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Webhooks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Webhooks;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC v2 Faza 12.2 — <see cref="WebhookRegistryUseCase"/> invariantları:
/// yalnız Root; hadisə adı normallaşır (BÖYÜK); http:// rədd; SSRF (loopback/private/link-local) rədd;
/// kimlik məlumatı olan URL rədd; sirr aqreqata düşmür.
/// </summary>
public class WebhookRegistryUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Root = new("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private const string ValidSecret = "abcdef0123456789xyz"; // 19 simvol, >= 16

    [Fact]
    public async Task Register_Blocked_When_No_Permission()
    {
        var uc = MakeUc(new Repo(), grantsPermission: false);
        var r = await uc.RegisterAsync(Tenant, Root, "FINE.PUBLISHED", "https://example.com/hook", ValidSecret);
        Assert.Equal(WebhookOutcome.NotAuthorized, r.Outcome);
    }

    [Theory]
    [InlineData("http://example.com/hook")]                 // HTTPS deyil
    [InlineData("https://localhost/hook")]                   // loopback ad
    [InlineData("https://127.0.0.1/hook")]                   // loopback IP
    [InlineData("https://192.168.1.10/hook")]                // private IPv4
    [InlineData("https://169.254.169.254/latest/meta-data")] // link-local (cloud metadata SSRF)
    [InlineData("https://user:pass@example.com/hook")]       // kimlik məlumatı
    public async Task Register_Rejects_Bad_Url(string url)
    {
        var uc = MakeUc(new Repo(), grantsPermission: true);
        var r = await uc.RegisterAsync(Tenant, Root, "FINE.PUBLISHED", url, ValidSecret);
        Assert.Equal(WebhookOutcome.InvalidInput, r.Outcome);
    }

    [Fact]
    public async Task Register_Short_Secret_Rejected()
    {
        var uc = MakeUc(new Repo(), grantsPermission: true);
        var r = await uc.RegisterAsync(Tenant, Root, "FINE.PUBLISHED", "https://example.com/hook", "short");
        Assert.Equal(WebhookOutcome.InvalidInput, r.Outcome);
    }

    [Fact]
    public async Task Register_Success_Normalises_Event_Name_To_Upper()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, grantsPermission: true);
        var r = await uc.RegisterAsync(Tenant, Root, "  fine.published  ", "https://example.com/hook", ValidSecret);
        Assert.Equal(WebhookOutcome.Ok, r.Outcome);
        Assert.Equal("FINE.PUBLISHED", r.Webhook!.EventType);
        // Plain secret yalnız repository-ə keçdi — aqreqat yalnız handle daşıyır.
        Assert.Equal(ValidSecret, repo.LastPlainSecret);
        Assert.NotEqual(ValidSecret, r.Webhook.Secret.Mask);
    }

    [Fact]
    public async Task Register_Rejects_Invalid_Event_Chars()
    {
        var uc = MakeUc(new Repo(), grantsPermission: true);
        var r = await uc.RegisterAsync(Tenant, Root, "fine published", "https://example.com/hook", ValidSecret);
        Assert.Equal(WebhookOutcome.InvalidInput, r.Outcome);
    }

    [Fact]
    public async Task Deactivate_Marks_Inactive_Without_Delete()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, grantsPermission: true);
        var register = await uc.RegisterAsync(Tenant, Root, "FINE.PUBLISHED", "https://example.com/hook", ValidSecret);
        var r = await uc.SetActiveAsync(Tenant, Root, register.Webhook!.Id, isActive: false);
        Assert.Equal(WebhookOutcome.Ok, r.Outcome);
        Assert.False(r.Webhook!.IsActive);
        Assert.Single(repo.Store);   // sətir SİLİNMİR.
    }

    [Fact]
    public async Task SetActive_NotFound_Returns_NotFound()
    {
        var uc = MakeUc(new Repo(), grantsPermission: true);
        var r = await uc.SetActiveAsync(Tenant, Root, Guid.NewGuid(), true);
        Assert.Equal(WebhookOutcome.NotFound, r.Outcome);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static WebhookRegistryUseCase MakeUc(Repo repo, bool grantsPermission,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
        => new(repo, new FakePermissions(grantsPermission),
               new StaticClock(T0, trust), new NoopDispatcher(), new NoopAudit());

    private sealed class Repo : IWebhookRepository
    {
        public ConcurrentDictionary<Guid, Webhook> Store { get; } = new();
        public string? LastPlainSecret { get; private set; }
        public Task<IReadOnlyList<Webhook>> ListAsync(Guid t, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Webhook>>(new List<Webhook>(Store.Values));
        public Task<Webhook?> GetAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult(Store.TryGetValue(id, out var w) ? w : null);
        public Task SaveAsync(Webhook w, string secret, CancellationToken ct = default) { Store[w.Id] = w; LastPlainSecret = secret; return Task.CompletedTask; }
        public Task UpdateActiveAsync(Guid t, Guid id, bool a, CancellationToken ct = default) => Task.CompletedTask;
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
