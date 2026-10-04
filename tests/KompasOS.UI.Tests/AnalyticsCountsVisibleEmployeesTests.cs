using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// «Analitika» aktorun GÖRDÜYÜ işçiləri sayır (canlı QA, 2026-10-04).
///
/// <para>
/// <b>Nə sınmışdı:</b> mağaza meneceri «İşçilər» siyahısında öz filialının 10 nəfərini görürdü,
/// «Analitika» isə «Cəmi 36 aktiv işçi» yazırdı — ekran filial əhatəsini oxumurdu və başqa
/// filialların ölçüsünü, rol tərkibini açırdı.
/// </para>
/// </summary>
public sealed class AnalyticsCountsVisibleEmployeesTests
{
    private static readonly Guid Own = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
    private static readonly Guid Other = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");

    [Fact]
    public async Task A_store_manager_sees_only_the_own_store_in_the_summary()
    {
        var vm = new AnalyticsViewModel(new Directory(), new Actor(t => StoreScope.ForStores(t, new[] { Own })));

        await vm.LoadAsync();

        Assert.Equal("Cəmi 2 aktiv işçi, 2 fərqli rol.", vm.Summary);
    }

    [Fact]
    public async Task A_company_wide_role_still_sees_the_whole_company()
    {
        var vm = new AnalyticsViewModel(new Directory(), new Actor(StoreScope.AllStores));

        await vm.LoadAsync();

        Assert.Equal("Cəmi 3 aktiv işçi, 2 fərqli rol.", vm.Summary);
    }

    private sealed class Directory : IEmployeeDirectory
    {
        private readonly IReadOnlyList<EmployeeSummary> _rows = new[]
        {
            new EmployeeSummary(Guid.NewGuid(), "Öz satıcı", SystemRole.Seller, "Satıcı", Own),
            new EmployeeSummary(Guid.NewGuid(), "Öz menecer", SystemRole.StoreManager, "Menecer", Own),
            new EmployeeSummary(Guid.NewGuid(), "Başqa satıcı", SystemRole.Seller, "Satıcı", Other),
        };

        public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_rows);

        public Task<IReadOnlyList<EmployeeSummary>> ListActiveByStoreAsync(
            TenantScope tenantScope, Guid storeId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<EmployeeSummary>>(_rows.Where(r => r.StoreId == storeId).ToList());
    }

    private sealed class Actor : ICurrentActorContext
    {
        private readonly Func<TenantScope, StoreScope> _stores;

        public Actor(Func<TenantScope, StoreScope> stores) => _stores = stores;

        public Guid ActorId { get; set; } = Guid.Parse("44444444-4444-4444-4444-444444444444");
        public SystemRole ActorRole { get; set; } = SystemRole.StoreManager;
#pragma warning disable CS0618 // test scope-u
        public TenantScope CurrentScope { get; } = TenantScope.ForTests(
            Guid.Parse("11111111-1111-1111-1111-111111111111"));
#pragma warning restore CS0618
        public StoreScope CurrentStoreScope => _stores(CurrentScope);
        public bool IsAuthenticated => true;

        public event EventHandler? AuthChanged { add { } remove { } }

        public void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope) { }
        public void SignOut() { }
        public bool HasPermission(Permission permission) => true;
        public void SetOverrides(IReadOnlySet<Permission> granted, IReadOnlySet<Permission> denied) { }
    }
}
