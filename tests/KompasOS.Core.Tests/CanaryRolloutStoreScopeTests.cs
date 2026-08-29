using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 13 D8: CanaryRolloutUseCase XÜSUSİ StoreScope tələbi.
// Canary deployment Root əməliyyatıdır — AllStores mütləq.
#pragma warning disable CS0618

public class CanaryRolloutStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d810");
    private static readonly Guid Store1 = new("11111111-0000-0000-0000-00000000d810");
    private static readonly Guid Actor = new("bbbbbbbb-0000-0000-0000-00000000d810");
    private static readonly Guid TargetTenant = new("eeeeeeee-0000-0000-0000-00000000d810");

    [Fact]
    public async Task AllStores_Root_Publish_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var id = await uc.PublishAsync(scope, "v1.2.3", new[] { TargetTenant }, Actor);

        Assert.NotEqual(Guid.Empty, id);
    }

    [Fact]
    public async Task ForStores_Publish_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { Store1 });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.PublishAsync(scope, "v1.2.3", new[] { TargetTenant }, Actor));

        Assert.Equal("canary.publish", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
    }

    [Fact]
    public async Task SingleStore_Rollback_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), Store1);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.RollbackAsync(scope, Guid.NewGuid(), "kritik səhv aşkar edildi", Actor));

        Assert.Equal("canary.rollback", ex.Operation);
    }

    [Fact]
    public async Task AllStores_Rollback_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var ok = await uc.RollbackAsync(scope, Guid.NewGuid(), "kritik səhv aşkar edildi", Actor);

        Assert.True(ok);
    }

    private static CanaryRolloutUseCase MakeUc() =>
        new(new StubVersions(), new NoopAudit());

    private sealed class StubVersions : IAppVersionStore
    {
        public Task<Guid> CreateAsync(string tag, IReadOnlyCollection<Guid> tenants, CancellationToken ct = default) =>
            Task.FromResult(Guid.NewGuid());
        public Task<bool> RollbackAsync(Guid id, CancellationToken ct = default) => Task.FromResult(true);
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
