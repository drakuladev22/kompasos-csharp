using System;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Tests;

#pragma warning disable CS0618

public class StoreScopeViolationExceptionTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Store1 = new("11111111-0000-0000-0000-000000000001");

    [Fact]
    public void Message_attempted_store_ID_maskalanır()
    {
        var attempted = new Guid("99999999-8888-7777-6666-abcdef987654");
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { Store1 });

        var ex = new StoreScopeViolationException(scope, attempted, "attendance.approve");

        // Tam GUID mesajda görünməməli — yalnız son 4 hex
        Assert.DoesNotContain("99999999", ex.Message);
        Assert.DoesNotContain(attempted.ToString(), ex.Message);
        Assert.Contains("7654", ex.Message);
        Assert.Contains("attendance.approve", ex.Message);
    }

    [Fact]
    public void Message_scope_kateqoriyasını_və_sayını_göstərir()
    {
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { Store1 });
        var ex = new StoreScopeViolationException(scope, Guid.NewGuid(), "op");

        Assert.Contains("ForStores", ex.Message);
        Assert.Contains("authorized stores=1", ex.Message);
    }

    [Fact]
    public void IsSecurityCritical_həmişə_true()
    {
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var ex = new StoreScopeViolationException(scope, Guid.NewGuid(), "op");

        Assert.True(ex.IsSecurityCritical);
    }

    [Fact]
    public void Properties_konstruktor_arqumentlərini_qaytarır()
    {
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), Store1);
        var attempted = Guid.NewGuid();
        var ex = new StoreScopeViolationException(scope, attempted, "checkin.approve");

        Assert.Same(scope, ex.ActorScope);
        Assert.Equal(attempted, ex.AttemptedStoreId);
        Assert.Equal("checkin.approve", ex.Operation);
    }

    [Fact]
    public void Operation_null_ArgumentNullException()
    {
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        Assert.Throws<ArgumentNullException>(() =>
            new StoreScopeViolationException(scope, Guid.NewGuid(), null!));
    }

    [Fact]
    public void ActorScope_null_ArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new StoreScopeViolationException(null!, Guid.NewGuid(), "op"));
    }
}

#pragma warning restore CS0618
