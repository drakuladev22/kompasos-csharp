using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Notifications;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Notifications;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC CHAT-1 Faza 3 — <see cref="TelegramConfigUseCase"/> invariantları:
/// yalnız Root/flag daşıyıcısı; token qısa olsa rədd; maska formatı; token maskalanmadan auditə düşmür.
/// </summary>
public class TelegramConfigUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Root = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Ordinary = new("33333333-3333-3333-3333-333333333333");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private const string ValidToken = "1234567890:ABCdefGHIjklMNOpqrSTUvwxyz1234567890xyz";

    [Fact]
    public async Task Get_Empty_When_No_Config()
    {
        var uc = MakeUc(new Repo(), grantsPermission: true);
        var r = await uc.GetAsync(Tenant, Root);
        Assert.Equal(TelegramConfigOutcome.Ok, r.Outcome);
        Assert.False(r.Config!.IsConfigured);
    }

    [Fact]
    public async Task Get_Rejects_When_Actor_Missing_Permission()
    {
        var uc = MakeUc(new Repo(), grantsPermission: false);
        var r = await uc.GetAsync(Tenant, Ordinary);
        Assert.Equal(TelegramConfigOutcome.NotAuthorized, r.Outcome);
    }

    [Fact]
    public async Task Replace_Short_Token_Rejected()
    {
        var uc = MakeUc(new Repo(), grantsPermission: true);
        var r = await uc.ReplaceAsync(Tenant, Root, botToken: "qısa", chatId: "@channel", isActive: null);
        Assert.Equal(TelegramConfigOutcome.InvalidInput, r.Outcome);
    }

    [Fact]
    public async Task Replace_Empty_Chat_Rejected()
    {
        var uc = MakeUc(new Repo(), grantsPermission: true);
        var r = await uc.ReplaceAsync(Tenant, Root, botToken: ValidToken, chatId: "  ", isActive: null);
        Assert.Equal(TelegramConfigOutcome.InvalidInput, r.Outcome);
    }

    [Fact]
    public async Task Replace_Success_Saves_And_Masks_Token()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, grantsPermission: true);
        var r = await uc.ReplaceAsync(Tenant, Root, ValidToken, "@channel", isActive: null);
        Assert.Equal(TelegramConfigOutcome.Ok, r.Outcome);
        Assert.True(r.Config!.IsConfigured);
        // Maska token-in son 4 simvolunu daşıyır — açıq mətn yoxdur.
        Assert.Equal("••••••••" + ValidToken[^4..], r.Config.Token.Mask);
        Assert.Equal(Tenant, repo.Saved!.Value.Tenant);
        Assert.Equal(ValidToken, repo.Saved.Value.Intent.PlainToken);
    }

    [Fact]
    public async Task Replace_First_Time_Defaults_To_Active()
    {
        // İlk konfiqurasiya: `isActive: null` → `true` (bot qurmaq onu işlətmək niyyətidir).
        var uc = MakeUc(new Repo(), grantsPermission: true);
        var r = await uc.ReplaceAsync(Tenant, Root, ValidToken, "@channel", isActive: null);
        Assert.True(r.Config!.IsActive);
    }

    [Fact]
    public async Task Replace_Preserves_Previous_Active_State_When_Null()
    {
        // Mövcud sətir `IsActive=false` idi → botu dəyişəndə `null` gəlsə, deaktiv qalmalıdır.
        var repo = new Repo
        {
            Existing = TelegramConfig.Hydrate(Tenant,
                new KompasOS.Core.Domain.Security.SecretHandle("••••wxyz", T0),
                "@channel", isActive: false, updatedBy: Root, updatedAtUtc: T0)
        };
        var uc = MakeUc(repo, grantsPermission: true);
        var r = await uc.ReplaceAsync(Tenant, Root, ValidToken, "@channel", isActive: null);
        Assert.False(r.Config!.IsActive);
    }

    [Fact]
    public async Task SetActive_When_Not_Configured_Returns_NotConfigured()
    {
        var uc = MakeUc(new Repo(), grantsPermission: true);
        var r = await uc.SetActiveAsync(Tenant, Root, isActive: true);
        Assert.Equal(TelegramConfigOutcome.NotConfigured, r.Outcome);
    }

    [Fact]
    public async Task SetActive_Toggles_Without_Touching_Token()
    {
        var repo = new Repo
        {
            Existing = TelegramConfig.Hydrate(Tenant,
                new KompasOS.Core.Domain.Security.SecretHandle("••••wxyz", T0),
                "@channel", isActive: true, updatedBy: Root, updatedAtUtc: T0)
        };
        var uc = MakeUc(repo, grantsPermission: true);
        var r = await uc.SetActiveAsync(Tenant, Root, isActive: false);
        Assert.Equal(TelegramConfigOutcome.Ok, r.Outcome);
        Assert.False(r.Config!.IsActive);
        Assert.Equal("••••wxyz", r.Config.Token.Mask);
    }

    [Fact]
    public async Task Untrusted_Clock_Blocks_Replace()
    {
        var uc = MakeUc(new Repo(), grantsPermission: true, trust: TimeTrustLevel.Untrusted);
        var r = await uc.ReplaceAsync(Tenant, Root, ValidToken, "@channel", null);
        Assert.Equal(TelegramConfigOutcome.UntrustedClock, r.Outcome);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static TelegramConfigUseCase MakeUc(
        Repo repo, bool grantsPermission,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
        => new(repo, new FakePermissions(grantsPermission),
               new StaticClock(T0, trust), new NoopDispatcher(), new NoopAudit());

    private sealed class Repo : ITelegramConfigRepository
    {
        public TelegramConfig? Existing { get; set; }
        public (Guid Tenant, TelegramReplacementIntent Intent, Guid Actor, DateTimeOffset At)? Saved { get; private set; }
        public Task<TelegramConfig?> GetAsync(Guid t, CancellationToken ct = default) => Task.FromResult(Existing);
        public Task SaveReplacementAsync(Guid t, TelegramReplacementIntent i, Guid u, DateTimeOffset at, CancellationToken ct = default)
        { Saved = (t, i, u, at); return Task.CompletedTask; }
        public Task SetActiveAsync(Guid t, bool a, Guid u, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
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
        private readonly DateTimeOffset _t;
        private readonly TimeTrustLevel _trust;
        public StaticClock(DateTimeOffset t, TimeTrustLevel trust) { _t = t; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) => Task.FromResult((_t, _trust));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    { public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> e, CancellationToken ct = default) => Task.CompletedTask; }
    private sealed class NoopAudit : IAuditLog
    { public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask; }
}
