using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using IServerClock = KompasOS.Core.UseCases.IServerClock;

namespace KompasOS.UI.Tests;

/// <summary>
/// «Açıq sessiyalar» → «Sessiyanı dayandır» (sahibin şikayəti, 2026-09-26: «dayandırsam da
/// sessiya bitmir»).
///
/// <para>
/// İki ekran qüsuru: (1) nəticə mətni siyahının yenilənməsi ilə dərhal silinirdi — operator
/// «dayandırıldı» təsdiqini heç görmürdü; (2) ÖZ sessiyasını dayandıran operator 60 saniyəlik
/// taymeri (üstəlik 3 ardıcıl yoxlamanı) gözləyirdi. Qəti ləğvin dərhal tətbiqi
/// <c>SessionLifecycleServiceTests</c>-dədir.
/// </para>
/// </summary>
public class SessionRevokeScreenTests
{
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-0000-0000-0000-0000000000c1");
    private static readonly Guid Operator = Guid.Parse("cccccccc-0000-0000-0000-0000000000c1");
    private static readonly Guid Other = Guid.Parse("cccccccc-0000-0000-0000-0000000000c2");
    private static readonly DateTimeOffset T0 = new(2026, 9, 26, 9, 0, 0, TimeSpan.Zero);
    private const string Reason = "Oğurlanmış noutbuk — dərhal bağlanmalıdır";

    [Fact]
    public async Task The_result_survives_the_list_refresh()
    {
        var f = new Fixture();
        await f.Vm.LoadAsync();

        f.Vm.SelectedSession = f.Vm.Sessions.Single(s => !s.IsCurrent);
        f.Vm.RevokeReason = Reason;
        await f.Vm.RevokeAsync();

        Assert.Contains("dayandırıldı", f.Vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
        // Siyahı yeniləndi: ləğv olunan sətir artıq görünmür.
        Assert.DoesNotContain(f.Vm.Sessions, s => s.Id == f.OtherSessionId);
        Assert.Equal(0, f.Lifecycle.CheckNowCalls);
    }

    [Fact]
    public async Task The_operators_own_session_is_marked()
    {
        var f = new Fixture();
        await f.Vm.LoadAsync();

        var own = Assert.Single(f.Vm.Sessions, s => s.IsCurrent);
        Assert.Equal(f.OwnSessionId, own.Id);
        Assert.Contains("siz", own.UserName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Revoking_the_own_session_checks_immediately()
    {
        var f = new Fixture();
        await f.Vm.LoadAsync();

        f.Vm.SelectedSession = f.Vm.Sessions.Single(s => s.IsCurrent);
        f.Vm.RevokeReason = Reason;
        await f.Vm.RevokeAsync();

        Assert.Equal(1, f.Lifecycle.CheckNowCalls);
        Assert.NotNull(f.Store.All[f.OwnSessionId].RevokedAt);
    }

    // ═════════════════════════ QOŞQU ═════════════════════════

    private sealed class Fixture
    {
        public Fixture()
        {
            Store.All[OwnSessionId] = Session(OwnSessionId, Operator);
            Store.All[OtherSessionId] = Session(OtherSessionId, Other);
            Lifecycle.Current = OwnSessionId;

            var useCase = new SessionManagementUseCase(Store, new AllowAll(), new FixedClock(), new NoopAudit());

            var actor = new CurrentActorContext();
#pragma warning disable CS0618 // test scope-u
            var scope = TenantScope.ForTests(Tenant);
            actor.SetAuthenticatedActor(Operator, SystemRole.Ceo, scope, StoreScope.AllStores(scope));
#pragma warning restore CS0618

            Vm = new SessionManagementViewModel(
                useCase, new Directory(), actor,
                NullLogger<SessionManagementViewModel>.Instance, Lifecycle);
        }

        public Guid OwnSessionId { get; } = Guid.NewGuid();
        public Guid OtherSessionId { get; } = Guid.NewGuid();
        public InMemorySessions Store { get; } = new();
        public RecordingLifecycle Lifecycle { get; } = new();
        public SessionManagementViewModel Vm { get; }
    }

    private static AuthSession Session(Guid id, Guid user) => new(
        id, Tenant, user, "hash-" + id.ToString("N"), SessionContext.AdminPanel,
        issuedAt: T0.AddHours(-1), expiresAt: T0.AddMinutes(10), lastSeenAt: T0.AddMinutes(-2),
        absoluteExpiry: T0.AddHours(7));

    internal sealed class InMemorySessions : IAuthSessionStore
    {
        public ConcurrentDictionary<Guid, AuthSession> All { get; } = new();

        public Task<AuthSession?> GetByTokenHashAsync(Guid tenantId, string tokenHash, CancellationToken ct = default)
            => Task.FromResult(All.Values.FirstOrDefault(s => s.TokenHash == tokenHash));
        public Task<AuthSession?> GetByIdAsync(Guid tenantId, Guid sessionId, CancellationToken ct = default)
            => Task.FromResult(All.TryGetValue(sessionId, out var s) ? s : null);
        public Task SaveAsync(AuthSession session, CancellationToken ct = default)
        { All[session.Id] = session; return Task.CompletedTask; }
        public Task<IReadOnlyList<AuthSession>> ListActiveAsync(
            Guid tenantId, DateTimeOffset nowUtc, int limit = 200, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AuthSession>>(All.Values.Where(s => s.IsValid(nowUtc)).ToList());
    }

    internal sealed class RecordingLifecycle : ISessionLifecycle
    {
        public Guid? Current { get; set; }
        public int CheckNowCalls { get; private set; }

        public Guid? CurrentSessionId => Current;
        public Task CheckNowAsync() { CheckNowCalls++; return Task.CompletedTask; }

        public bool HasActiveSession => true;
        public Task StartAsync(Guid tenantId, Guid employeeId, SessionProfile profile, CancellationToken ct = default)
            => Task.CompletedTask;
        public void NotifyActivity() { }
        public Task EndAsync(SessionEndReason reason, CancellationToken ct = default) => Task.CompletedTask;
#pragma warning disable CS0067 // hadisə bu testdə atılmır
        public event EventHandler<SessionEndedEventArgs>? SessionEnded;
#pragma warning restore CS0067
    }

    private sealed class Directory : IEmployeeDirectory
    {
#pragma warning disable CS0618
        public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<EmployeeSummary>>(new List<EmployeeSummary>
            {
                new(Operator, "Operator Test", SystemRole.Ceo, "CEO", null),
                new(Other, "Başqa İşçi", SystemRole.Seller, "Satıcı", null),
            });
#pragma warning restore CS0618
    }

    private sealed class FixedClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((T0, TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class AllowAll : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }
}
