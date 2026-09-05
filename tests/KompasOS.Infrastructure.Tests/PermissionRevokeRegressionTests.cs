using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Senior review #6 reqressiyası — <see cref="SupabasePermissionService"/> Revoke.
/// <para>
/// BUG-IN ÖZÜ: Revoke sırf <c>UPDATE</c> idi (Grant isə upsert). İcazə ROL-DEFOLTUNDAN
/// gəldikdə <c>user_permission_overrides</c>-də sətir OLMUR → <c>UPDATE</c> 0 sətir
/// dəyişir → heç nə baş vermir. Buna baxmayaraq <c>rows</c> yoxlanmırdı və kod
/// «geri alındı» LOGLAYIRDI, UI isə uğur göstərirdi. Yəni «HR Admin-dən can_publish_fines
/// icazəsini götür» əməliyyatı SÜKUTLA effektsiz idi.
/// </para>
/// <para>
/// Real DB üzərində uçdan-uca yoxlama <c>KOMPASOS_TEST_PG_DSN</c> opt-in gate-i tələb edir
/// (bax <see cref="RlsTestFixture"/>); burada invariantın özü — SQL-in upsert olması və
/// fail-closed davranış — DB-siz yoxlanılır.
/// </para>
/// </summary>
// Bu sinif BOŞ Postgres-də işləyə BİLMİR: sorğular `kompasos.*` production sxemasına
// dəyir (42P01). Ona görə `Postgres` deyil, `KompasosSchema` trait-i — CI-nin konteyner
// job-u onu SÜZÜR, çünki konteyner boş qalxır. Real dev DSN veriləndə (ci.yml,
// KOMPASOS_TEST_PG_DSN sirri) həmin testlər Windows job-unda qaçır.
[Trait("Requires", "KompasosSchema")]
public class PermissionRevokeRegressionTests
{
    /// <summary>Revoke MÜTLƏQ deny sətri yaratmalıdır — sadəcə mövcud sətri yeniləmək azdır.</summary>
    [Fact]
    public void RevokeSql_Is_An_Upsert_Not_A_Bare_Update()
    {
        var sql = SupabasePermissionService.RevokeSql;

        Assert.Contains("INSERT INTO kompasos.user_permission_overrides", sql);
        Assert.Contains("ON CONFLICT (user_id, flag_code) DO UPDATE", sql);
        Assert.Contains("'DENY'::kompasos.permission_effect", sql);
        // Köhnə (səhv) forma: `UPDATE kompasos.user_permission_overrides upo SET ...`
        Assert.DoesNotContain("UPDATE kompasos.user_permission_overrides", sql);
    }

    /// <summary>Grant və Revoke eyni yazma naxışını paylaşır — asimmetriya bug-ın kökü idi.</summary>
    [Fact]
    public void GrantSql_And_RevokeSql_Are_Symmetric()
    {
        var grant = SupabasePermissionService.GrantSql;
        var revoke = SupabasePermissionService.RevokeSql;

        Assert.Contains("ON CONFLICT (user_id, flag_code) DO UPDATE", grant);
        Assert.Contains("ON CONFLICT (user_id, flag_code) DO UPDATE", revoke);
        Assert.Contains("'GRANT'::kompasos.permission_effect", grant);
        Assert.Contains("'DENY'::kompasos.permission_effect", revoke);
        // Yalnız effect enum dəyəri ilə fərqlənməlidirlər.
        Assert.Equal(
            grant.Replace("'GRANT'", "'«EFFECT»'"),
            revoke.Replace("'DENY'", "'«EFFECT»'"));
    }

    /// <summary>Hər ikisi tenant filterini saxlayır (SEC-008 — cross-tenant override yazılmasın).</summary>
    [Fact]
    public void Both_Statements_Keep_Tenant_Guard()
    {
        Assert.Contains("@tenantId::uuid IS NULL", SupabasePermissionService.GrantSql);
        Assert.Contains("e.tenant_id = @tenantId", SupabasePermissionService.GrantSql);
        Assert.Contains("@tenantId::uuid IS NULL", SupabasePermissionService.RevokeSql);
        Assert.Contains("e.tenant_id = @tenantId", SupabasePermissionService.RevokeSql);
    }

    /// <summary>
    /// Config/DSN yoxdursa Revoke SÜKUTLA <c>return</c> etməməlidir — əks halda çağıran
    /// «geri alındı» göstərir, icazə isə istifadəçidə qalır.
    /// </summary>
    [Fact]
    public async Task Revoke_Without_Config_Throws_Instead_Of_Silently_Returning()
    {
        var svc = new SupabasePermissionService(
            new NoConfigManager(), NullLogger<SupabasePermissionService>.Instance, NoopAudit.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.RevokePermissionAsync(
                TenantScope.Root, Guid.NewGuid(), Guid.NewGuid(),
                PermissionCatalog.DbKey(Permission.CanPublishFines)));
    }

    /// <summary>Oxu yolu isə fail-closed <c>false</c> qaytarır (davranış dəyişməyib).</summary>
    [Fact]
    public async Task HasPermission_Without_Config_Is_FailClosed_False()
    {
        var svc = new SupabasePermissionService(
            new NoConfigManager(), NullLogger<SupabasePermissionService>.Instance, NoopAudit.Instance);

        Assert.False(await svc.HasPermissionAsync(
            TenantScope.Root, Guid.NewGuid(), PermissionCatalog.DbKey(Permission.CanPublishFines)));
    }

    private sealed class NoConfigManager : IConfigManager
    {
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<KompasConfig?>(null);
        public bool Exists => false;
        public string ConfigFilePath => "(yoxdur)";
    }
}
