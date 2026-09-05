using System;
using KompasOS.Core.Domain.Auth;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// SEC-008 — sorğuların tenant qapısı KODDA qalırmı.
///
/// <para>
/// Bu iki zəmanət əvvəl <c>TenantIsolationRegressionTests</c>-də BOŞ GÖVDƏLİ «Skip» marker idi:
/// «Batch B refactor: SupabaseRootControlService WHERE tenant_id filter alanda» və
/// «SupabaseSupportTicketRepository.GetThreadAsync fail-closed AssertTenantMatch olanda». Refaktor
/// FAKTİKİ olaraq edilib — hər iki sorğuda süzgəc var — lakin sübutu yox idi, çünki SQL
/// sətiriçi qurulurdu və yalnız canlı bazada görünürdü. SQL indi ayrıca üzvdür, ona görə
/// yoxlama DB-siz, hər push-da qaçır.
/// </para>
///
/// <para>
/// <b>Nəyi tutur:</b> kimsə süzgəci silsə, ya da parametr dəyərini «sadəlik üçün» həmişə
/// <c>DBNull</c> etsə (yəni hər sessiya Root kimi davransa), testlər dərhal qırmızı olur.
/// </para>
/// </summary>
public class TenantGuardSqlShapeTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");

    // ───────────────── system_limits (Root Panel parametrləri) ─────────────────

    [Fact]
    public void RootControl_select_keeps_the_tenant_filter_when_the_column_exists()
    {
        var shape = new SupabaseRootControlService.SchemaShape(
            KeyColumn: "limit_key", ValueColumn: "limit_value", HasTenant: true,
            HasValueType: false, HasChangedBy: false, HasChangedAt: false);

        var sql = SupabaseRootControlService.BuildSelectSql(shape);

        Assert.Contains("tenant_id = @tenantId", sql, StringComparison.Ordinal);
        Assert.Contains("FROM kompasos.system_limits", sql, StringComparison.Ordinal);
        Assert.Contains("limit_key = @k", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Köhnə sxemdə (<c>tenant_id</c> sütunu yoxdur) süzgəc əlavə edilə BİLMƏZ — əks halda
    /// sorğu 42703 ilə çökərdi. Bu hal qəsdəndir və sənədləşdirilir.
    /// </summary>
    [Fact]
    public void RootControl_select_omits_the_filter_only_when_the_column_is_absent()
    {
        var shape = new SupabaseRootControlService.SchemaShape(
            KeyColumn: "key", ValueColumn: "value", HasTenant: false,
            HasValueType: false, HasChangedBy: false, HasChangedAt: false);

        var sql = SupabaseRootControlService.BuildSelectSql(shape);

        Assert.DoesNotContain("tenant_id", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void RootControl_passes_the_tenant_id_for_a_normal_scope_and_null_only_for_root()
    {
        Assert.Equal(Tenant, SupabaseRootControlService.TenantParamValue(TenantScope.Create(Tenant)));
        Assert.Equal(DBNull.Value, SupabaseRootControlService.TenantParamValue(TenantScope.Root));
    }

    // ───────────────── support_tickets (developer support-desk) ─────────────────

    [Fact]
    public void SupportThread_head_query_filters_by_tenant()
    {
        Assert.Contains("tenant_id = @tenantId",
            SupabaseSupportTicketRepository.SelectThreadHeadSql, StringComparison.Ordinal);
        Assert.Contains("WHERE id = @id",
            SupabaseSupportTicketRepository.SelectThreadHeadSql, StringComparison.Ordinal);
    }

    [Fact]
    public void SupportThread_opens_the_cross_tenant_branch_only_for_root()
    {
        Assert.Equal(Tenant, SupabaseSupportTicketRepository.ThreadTenantParamValue(TenantScope.Create(Tenant)));
        Assert.Equal(DBNull.Value, SupabaseSupportTicketRepository.ThreadTenantParamValue(TenantScope.Root));
    }
}
