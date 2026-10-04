using System;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Tests;

// Test faylı TenantScope.ForTests-i açıq susdurur (StoreScopeTests-dəki naxış).
#pragma warning disable CS0618

/// <summary>
/// ROLUN FİLİAL ƏHATƏSİ — TƏK QAYDA (canlı QA, 2026-10-04).
///
/// <para>
/// <b>Nə sınmışdı:</b> qayda yalnız login ekranında yazılmışdı, rol üzrə ekran çəkilişi aləti
/// isə HƏR rola <see cref="StoreScope.AllStores"/> verirdi. Mağaza meneceri çəkilişdə şirkətin
/// bütün 36 işçisini görürdü, real login-də isə yalnız öz filialını görür — yəni «hər rol nə
/// görür» gəzintisi filial sızması xətalarını struktur olaraq tuta bilmirdi.
/// </para>
/// </summary>
public sealed class StoreScopeForRoleTests
{
    private static readonly TenantScope Tenant = TenantScope.ForTests(new Guid("aaaaaaaa-0000-0000-0000-000000000001"));
    private static readonly Guid Home = new("11111111-0000-0000-0000-000000000001");
    private static readonly Guid Other = new("22222222-0000-0000-0000-000000000002");

    [Fact]
    public void Seller_sees_only_the_home_store()
    {
        var scope = StoreScope.ForRole(Tenant, SystemRole.Seller, Home, assignedStoreIds: new[] { Other });

        Assert.Equal(StoreScopeCategory.SingleStore, scope!.Category);
        Assert.Equal(new[] { Home }, scope.StoreIds);
    }

    [Fact]
    public void Store_manager_sees_only_the_home_store()
    {
        var scope = StoreScope.ForRole(Tenant, SystemRole.StoreManager, Home, assignedStoreIds: null);

        Assert.Equal(StoreScopeCategory.ForStores, scope!.Category);
        Assert.Equal(new[] { Home }, scope.StoreIds);
    }

    [Fact]
    public void Camera_operator_sees_the_assigned_stores()
    {
        var scope = StoreScope.ForRole(Tenant, SystemRole.CameraOperator, Home, assignedStoreIds: new[] { Home, Other });

        Assert.Equal(StoreScopeCategory.ForStores, scope!.Category);
        Assert.True(scope.CoversStore(Home));
        Assert.True(scope.CoversStore(Other));
    }

    [Fact]
    public void Camera_operator_without_assignments_falls_back_to_the_home_store()
    {
        var scope = StoreScope.ForRole(Tenant, SystemRole.CameraOperator, Home, assignedStoreIds: Array.Empty<Guid>());

        Assert.Equal(StoreScopeCategory.SingleStore, scope!.Category);
        Assert.Equal(new[] { Home }, scope.StoreIds);
    }

    [Theory]
    [InlineData(SystemRole.Seller)]
    [InlineData(SystemRole.StoreManager)]
    [InlineData(SystemRole.CameraOperator)]
    public void Store_bound_role_without_a_home_store_gets_no_scope(SystemRole role) =>
        // Fail-closed: AllStores-a düşsəydi, store_id-si NULL olan satıcı bütün şəbəkəni görərdi.
        Assert.Null(StoreScope.ForRole(Tenant, role, homeStoreId: null, assignedStoreIds: null));

    [Theory]
    [InlineData(SystemRole.Root)]
    [InlineData(SystemRole.Ceo)]
    [InlineData(SystemRole.Admin)]
    [InlineData(SystemRole.HrAdmin)]
    public void Company_wide_roles_see_all_stores_even_with_a_home_store(SystemRole role) =>
        Assert.Equal(StoreScopeCategory.AllStores, StoreScope.ForRole(Tenant, role, Home, null)!.Category);
}

#pragma warning restore CS0618
