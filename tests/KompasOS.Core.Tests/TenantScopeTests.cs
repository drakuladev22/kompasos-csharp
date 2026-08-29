using System;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Tests;

// Batch A tenant foundation testləri. `ForTests` factory Obsolete-dir — istehsalata
// gedən heç bir kod bu warning-i basıb keçirməməlidir; test faylı isə açıq susdurur.
#pragma warning disable CS0618

public class TenantScopeTests
{
    [Fact]
    public void Create_Guid_Empty_atır()
    {
        var ex = Assert.Throws<ArgumentException>(() => TenantScope.Create(Guid.Empty));
        Assert.Contains("SEC-008", ex.Message);
    }

    [Fact]
    public void Create_valid_Guid_qaytarır_IsRoot_false()
    {
        var scope = TenantScope.Create(Guid.NewGuid());
        Assert.False(scope.IsRoot);
        Assert.NotEqual(Guid.Empty, scope.TenantId);
    }

    [Fact]
    public void Root_sentinel_adi_Create_ilə_yaradıla_bilməz()
    {
        var rootSentinel = new Guid("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF");
        Assert.Throws<ArgumentException>(() => TenantScope.Create(rootSentinel));
    }

    [Fact]
    public void Root_property_IsRoot_true_qaytarır()
    {
        Assert.True(TenantScope.Root.IsRoot);
    }

    [Fact]
    public void Assert_mismatch_TenantMismatchException_atır()
    {
        var scope = TenantScope.Create(Guid.NewGuid());
        var otherTenant = Guid.NewGuid();

        var ex = Assert.Throws<TenantMismatchException>(() => scope.Assert(otherTenant, "test.op"));
        Assert.Equal("test.op", ex.Operation);
        Assert.Equal(otherTenant, ex.ExpectedTenantId);
        Assert.Equal(scope.TenantId, ex.ActualTenantId);
    }

    [Fact]
    public void Assert_match_uğurla_keçir()
    {
        var tenantId = Guid.NewGuid();
        var scope = TenantScope.Create(tenantId);

        // Exception atmamalı
        scope.Assert(tenantId, "test.op");
    }

    [Fact]
    public void Assert_Root_hər_hansı_tenant_üçün_keçir()
    {
        // Root cross-tenant əməliyyat edə bilər (vendor analytics)
        TenantScope.Root.Assert(Guid.NewGuid(), "vendor.query");
        TenantScope.Root.Assert(Guid.NewGuid(), "canary.rollout");
    }

    [Fact]
    public void ForTests_factory_valid_scope_yaradır()
    {
        var id = Guid.NewGuid();
        var scope = TenantScope.ForTests(id);

        Assert.Equal(id, scope.TenantId);
        Assert.False(scope.IsRoot);
    }
}

#pragma warning restore CS0618
