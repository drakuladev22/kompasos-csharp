using System;
using System.Collections.Generic;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Tests;

// Batch D — Wave 8 StoreScope foundation testləri. TenantScope.ForTests + StoreScope.ForTests
// obsolete-dir — istehsalata gedən heç bir kod bu warning-i basıb keçirməməlidir; test faylı
// isə açıq susdurur (Batch A-dakı naxış).
#pragma warning disable CS0618

public class StoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Store1 = new("11111111-0000-0000-0000-000000000001");
    private static readonly Guid Store2 = new("22222222-0000-0000-0000-000000000002");
    private static readonly Guid Store3 = new("33333333-0000-0000-0000-000000000003");

    private static TenantScope TenantScopeA() => TenantScope.ForTests(Tenant);

    [Fact]
    public void AllStores_kateqoriyası_qurulur_və_boş_set_saxlayır()
    {
        var scope = StoreScope.AllStores(TenantScopeA());

        Assert.Equal(StoreScopeCategory.AllStores, scope.Category);
        Assert.Empty(scope.StoreIds);
        Assert.Equal(Tenant, scope.Tenant.TenantId);
    }

    [Fact]
    public void ForStores_1_mağaza_ilə_qurulur()
    {
        var scope = StoreScope.ForStores(TenantScopeA(), new[] { Store1 });

        Assert.Equal(StoreScopeCategory.ForStores, scope.Category);
        Assert.Single(scope.StoreIds);
        Assert.Contains(Store1, scope.StoreIds);
    }

    [Fact]
    public void ForStores_çoxlu_mağaza_ilə_qurulur()
    {
        var scope = StoreScope.ForStores(TenantScopeA(), new[] { Store1, Store2, Store3 });

        Assert.Equal(3, scope.StoreIds.Count);
    }

    [Fact]
    public void ForStores_boş_set_ArgumentException_atır()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            StoreScope.ForStores(TenantScopeA(), Array.Empty<Guid>()));

        Assert.Contains("AllStores", ex.Message);
    }

    [Fact]
    public void ForStores_Guid_Empty_ArgumentException_atır()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            StoreScope.ForStores(TenantScopeA(), new[] { Store1, Guid.Empty }));

        Assert.Contains("tap-me-later", ex.Message);
    }

    [Fact]
    public void SingleStore_kateqoriyası_qurulur()
    {
        var scope = StoreScope.SingleStore(TenantScopeA(), Store1);

        Assert.Equal(StoreScopeCategory.SingleStore, scope.Category);
        Assert.Single(scope.StoreIds);
        Assert.Contains(Store1, scope.StoreIds);
    }

    [Fact]
    public void SingleStore_Guid_Empty_ArgumentException_atır()
    {
        Assert.Throws<ArgumentException>(() =>
            StoreScope.SingleStore(TenantScopeA(), Guid.Empty));
    }

    [Fact]
    public void Assert_AllStores_hər_hansı_mağaza_üçün_keçir()
    {
        var scope = StoreScope.AllStores(TenantScopeA());

        // Exception atmamalı — HR_Admin bütün mağazaları görür
        scope.Assert(Store1, "test.op");
        scope.Assert(Store2, "test.op");
        scope.Assert(Guid.NewGuid(), "test.op");
    }

    [Fact]
    public void Assert_ForStores_öz_mağazası_keçir_başqası_throw()
    {
        var scope = StoreScope.ForStores(TenantScopeA(), new[] { Store1, Store2 });

        // Öz mağazaları
        scope.Assert(Store1, "attendance.approve");
        scope.Assert(Store2, "attendance.approve");

        // Kənar mağaza
        var ex = Assert.Throws<StoreScopeViolationException>(() =>
            scope.Assert(Store3, "attendance.approve"));
        Assert.Equal(Store3, ex.AttemptedStoreId);
        Assert.Equal("attendance.approve", ex.Operation);
    }

    [Fact]
    public void Assert_SingleStore_yalnız_öz_mağazası_keçir()
    {
        var scope = StoreScope.SingleStore(TenantScopeA(), Store1);

        scope.Assert(Store1, "checkin.step_b");

        Assert.Throws<StoreScopeViolationException>(() =>
            scope.Assert(Store2, "checkin.step_b"));
    }

    [Fact]
    public void Assert_Guid_Empty_ArgumentException_atır()
    {
        var scope = StoreScope.AllStores(TenantScopeA());

        // Guid.Empty attemptedStoreId qadağandır — record-un store_id-si doldurulmalıdır
        Assert.Throws<ArgumentException>(() => scope.Assert(Guid.Empty, "op"));
    }

    [Fact]
    public void CoversStore_yumşaq_yoxlamada_throw_etmir()
    {
        var scope = StoreScope.ForStores(TenantScopeA(), new[] { Store1 });

        Assert.True(scope.CoversStore(Store1));
        Assert.False(scope.CoversStore(Store2));
        Assert.False(scope.CoversStore(Guid.Empty)); // boş ID heç vaxt keçmir
    }

    [Fact]
    public void CoversStore_AllStores_hər_şeyi_qaytarır_true()
    {
        var scope = StoreScope.AllStores(TenantScopeA());

        Assert.True(scope.CoversStore(Store1));
        Assert.True(scope.CoversStore(Guid.NewGuid()));
    }

    [Fact]
    public void Batch_Assert_hamısı_keçər_tenant_və_store_uyğun()
    {
        var scope = StoreScope.ForStores(TenantScopeA(), new[] { Store1, Store2 });

        // Batch: tenant uyğun, hər iki store scope-a aiddir
        scope.Assert(TenantScopeA(), new[] { Store1, Store2 }, "bulk.import");
    }

    [Fact]
    public void Batch_Assert_bir_dənə_uyğunsuz_store_throw()
    {
        var scope = StoreScope.ForStores(TenantScopeA(), new[] { Store1 });

        Assert.Throws<StoreScopeViolationException>(() =>
            scope.Assert(TenantScopeA(), new[] { Store1, Store2 }, "bulk.import"));
    }

    [Fact]
    public void Batch_Assert_cross_tenant_TenantMismatch_atır()
    {
        var scope = StoreScope.ForStores(TenantScopeA(), new[] { Store1 });
        var otherTenant = TenantScope.ForTests(new Guid("bbbbbbbb-0000-0000-0000-000000000002"));

        Assert.Throws<TenantMismatchException>(() =>
            scope.Assert(otherTenant, new[] { Store1 }, "bulk.import"));
    }

    [Fact]
    public void Ctor_null_tenant_ArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => StoreScope.AllStores(null!));
        Assert.Throws<ArgumentNullException>(() => StoreScope.ForStores(null!, new[] { Store1 }));
        Assert.Throws<ArgumentNullException>(() => StoreScope.SingleStore(null!, Store1));
    }

    [Fact]
    public void ForStores_null_enumerable_ArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
            StoreScope.ForStores(TenantScopeA(), null!));
    }

    [Fact]
    public void ForStores_dublikat_ID_normallaşdırılır()
    {
        var scope = StoreScope.ForStores(TenantScopeA(), new[] { Store1, Store1, Store2 });

        Assert.Equal(2, scope.StoreIds.Count);
    }
}

#pragma warning restore CS0618
