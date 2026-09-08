using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.WhatsNew;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.WhatsNew;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 13 D9: WhatsNewUseCase XÜSUSİ StoreScope tələbi.
// Publish şəbəkə-səviyyəli dəyişiklik-jurnalı — AllStores mütləq;
// Fetch/Dismiss self-service, öz scope-unda işləyir (test yoxdur — scope tələb etmir).
#pragma warning disable CS0618

public class WhatsNewStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d840");
    private static readonly Guid Store1 = new("11111111-0000-0000-0000-00000000d840");
    private static readonly Guid Root = new("bbbbbbbb-0000-0000-0000-00000000d840");

    [Fact]
    public async Task AllStores_Root_Publish_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var entry = await uc.PublishAsync(scope, Tenant, Root, SystemRole.Root, "v2.0.0", "Yeni funksiyalar", "Dörd yeni ekran əlavə edildi");

        Assert.NotNull(entry);
    }

    [Fact]
    public async Task ForStores_Publish_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { Store1 });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.PublishAsync(scope, Tenant, Root, SystemRole.Root, "v2.0.0", "Yeni funksiyalar", "Dörd yeni ekran əlavə edildi"));

        Assert.Equal("whatsnew.publish", ex.Operation);
    }

    [Fact]
    public async Task SingleStore_Publish_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), Store1);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.PublishAsync(scope, Tenant, Root, SystemRole.Root, "v2.0.0", "Yeni", "gövdə mətni burada"));

        Assert.True(ex.IsSecurityCritical);
    }

    /// <summary>
    /// #61 — ikinci qat ARTIQ ROL DEYİL, BAYRAQDIR. Scope AllStores keçir, lakin
    /// <c>can_publish_whats_new</c> yoxdursa nəşr yenə bloklanır (defense-in-depth qorunur,
    /// sadəcə qapının mənbəyi kataloqa köçüb).
    /// </summary>
    [Fact]
    public async Task AllStores_amma_bayraq_yoxdursa_UnauthorizedAccess_atır()
    {
        var uc = new WhatsNewUseCase(
            new StubRepo(), new FakeClock(), new NoopEvents(), new NoopAudit(), new DenyAllPermissions());
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.PublishAsync(scope, Tenant, Root, SystemRole.HrAdmin, "v2.0.0", "Yeni", "gövdə mətni burada"));
    }

    private sealed class DenyAllPermissions : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private static WhatsNewUseCase MakeUc() =>
        new(new StubRepo(), new FakeClock(), new NoopEvents(), new NoopAudit(), AlwaysAllowPermissions.Instance);

    private sealed class StubRepo : IWhatsNewRepository
    {
        public Task SaveAsync(WhatsNewEntry entry, CancellationToken ct = default) => Task.CompletedTask;
        public Task<WhatsNewEntry?> GetByIdAsync(Guid tenantId, Guid entryId, CancellationToken ct = default) => Task.FromResult<WhatsNewEntry?>(null);
        public Task<IReadOnlyList<WhatsNewEntry>> ListActiveAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<WhatsNewEntry>>(Array.Empty<WhatsNewEntry>());
        public Task SaveDismissalAsync(Guid tenantId, Guid entryId, Guid empId, DateTimeOffset when, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlySet<Guid>> GetDismissedEntryIdsAsync(Guid tenantId, Guid empId, CancellationToken ct = default) => Task.FromResult<IReadOnlySet<Guid>>(new HashSet<Guid>());
    }

    private sealed class FakeClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopEvents : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
