using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// İcmal gözləyən cərimələr AKTORUN FİLİAL SAHƏSİ üzrə oxunur (canlı QA, 2026-09-26).
///
/// <para>
/// Əvvəl icmal ekranları tək filial soruşurdu və o filial <c>Guid.Empty</c> idi — siyahı
/// həmişə boş qalırdı, cərimə nəşr oluna bilmirdi. Yeni sorğu filial dəstini bir dəfədə
/// süzür; burada iki adapterin (yaddaş və Postgres) EYNİ sərhədi saxladığı yoxlanılır:
/// yad şirkət heç vaxt, yad filial isə yalnız «bütün filiallar» sahəsində görünür.
/// </para>
/// </summary>
public class PendingFineReviewScopeTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Enza = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Genclik = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static Fine Pending(Guid tenant, Guid store) => Fine.Issue(
        fineId: Guid.NewGuid(), tenantId: tenant, employeeId: Guid.NewGuid(), storeId: store,
        source: FineSource.AutoDelay, amount: new Money(20m),
        issuedAt: DateTimeOffset.UtcNow.AddHours(-1), leaveRequestId: Guid.NewGuid());

    private static async Task<InMemoryFineRepository> SeedAsync()
    {
        var repo = new InMemoryFineRepository();
        IFineRepository port = repo;
        await port.SaveAsync(TenantScope.Create(TenantA), Pending(TenantA, Enza));
        await port.SaveAsync(TenantScope.Create(TenantA), Pending(TenantA, Genclik));
        await port.SaveAsync(TenantScope.Create(TenantB), Pending(TenantB, Enza));
        return repo;
    }

    [Fact]
    public async Task All_stores_sees_every_store_of_its_own_company_only()
    {
        var repo = await SeedAsync();

        var list = await repo.ListPendingReviewInScopeAsync(StoreScope.AllStores(TenantScope.Create(TenantA)));

        Assert.Equal(2, list.Count);
        Assert.All(list, f => Assert.Equal(TenantA, f.TenantId));
    }

    [Fact]
    public async Task A_store_cluster_sees_only_its_stores()
    {
        var repo = await SeedAsync();

        var list = await repo.ListPendingReviewInScopeAsync(
            StoreScope.ForStores(TenantScope.Create(TenantA), new[] { Enza }));

        var only = Assert.Single(list);
        Assert.Equal(Enza, only.StoreId);
        Assert.Equal(TenantA, only.TenantId);
    }

    [Fact]
    public void The_sql_keeps_both_the_tenant_and_the_store_filter()
    {
        var sql = Regex.Replace(SupabaseFineRepository.PendingReviewInScopeFilter, @"\s+", " ");

        Assert.Contains("f.status = 'PENDING_REVIEW'", sql, StringComparison.Ordinal);
        Assert.Contains("(@allStores OR f.store_id = ANY(@storeIds))", sql, StringComparison.Ordinal);
        Assert.Contains("(@tenantId::uuid IS NULL OR f.tenant_id = @tenantId)", sql, StringComparison.Ordinal);
    }
}
