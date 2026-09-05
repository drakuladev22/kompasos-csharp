using System;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Infrastructure.Database;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Wave 12 Batch C - real Postgres RLS smoke test-leri.
/// <para>
/// <b>Niye real DB teleb olunur:</b> set_config/current_setting/current_tenant_id() semantikasi
/// ve WITH CHECK / USING qollarinin ferqli qapilari yalniz heqiqi Postgres runtime-inda
/// yoxlanila biler. Test-ler rls_test ayrica schema-sinda ishleyir - real kompasos.fines-e
/// toxunmur (bax <see cref="RlsTestFixture"/> bashligindaki izah).
/// </para>
/// <para>
/// <b>Skip strategiyasi:</b> xunit 2.5.3 dinamik Skip-i desteklemir; KOMPASOS_TEST_PG_DSN
/// yoxdursa her test erken return edir (Passed gorunur, opt-in). Bax
/// <see cref="SupabaseFineRepositoryTests"/> bashligindaki eyni naxish izahi.
/// </para>
/// <para>
/// <b>Test icra sirasi:</b> CollectionDefinition ile paralelizasiya SONDURULUB - her test
/// schema-ni reset edir ve 2 tenant seed edir; paralel icra seed race-e salir.
/// </para>
/// </summary>
[Collection("RlsIntegration")]
// CI: `Integration tests (Postgres RLS)` iş axını Linux-da MƏHZ bu trait-i süzür.
// Şərt: sinif BOŞ Postgres-də işləməlidir — lazım olan cədvəlləri ÖZÜ qurur və
// `kompasos.*` production sxemasına dəymir. Sxemə ehtiyacı olanlar
// `Requires=KompasosSchema` daşıyır və bu job-da süzülür.
[Trait("Requires", "Postgres")]
public sealed class RlsIntegrationTests
{
    private static bool NoDsn => string.IsNullOrWhiteSpace(RlsTestFixture.Dsn);

    private static async Task<NpgsqlDataSource> PreparedSourceAsync()
    {
        var source = RlsTestFixture.CreateDataSource();
        await RlsTestFixture.ApplySchemaAsync(source);
        await RlsTestFixture.ResetFinesTableAsync(source);
        await RlsTestFixture.SeedTwoTenantsAsync(source);
        return source;
    }

    private static async Task<long> CountAsync(NpgsqlConnection conn, string where = "TRUE", Guid? tenant = null)
    {
        await using var cmd = new NpgsqlCommand($"SELECT count(*) FROM rls_test.fines WHERE {where}", conn);
        if (tenant is { } t) cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = t;
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    // ───────────────────────────── SELECT (USING qolu) ─────────────────────────────

    /// <summary>
    /// SEC-008-in ƏSAS zəmanəti: A şirkətinin sessiyası B-nin sətrini GÖRMÜR.
    /// <para>
    /// Bu test əvvəl <c>TenantIsolationRegressionTests</c>-də boş gövdəli «Skip» marker idi
    /// («Batch C: Testcontainers + real RLS policy tələb edir»). İnfrastruktur artıq var —
    /// CI TLS-li Postgres qaldırır — ona görə marker əvəzinə REAL yoxlama yazıldı.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Rls_policy_blocks_cross_tenant_select()
    {
        if (NoDsn) return;
        await using var source = await PreparedSourceAsync();

        await using var a = await RlsTestFixture.OpenScopeAsync(source, RlsTestFixture.TenantA);

        // Filtrsiz oxu: yalnız ÖZ sətri.
        Assert.Equal(1, await CountAsync(a.Connection));
        // Açıq şəkildə B-ni istəsək də — boş nəticə. Policy sorğunun ÜSTÜNDƏN keçir.
        Assert.Equal(0, await CountAsync(a.Connection, "tenant_id = @t", RlsTestFixture.TenantB));
    }

    /// <summary>Vendor (master) qolu: OR şərti açılır və hər iki şirkət görünür.</summary>
    [Fact]
    public async Task Master_scope_sees_every_tenant()
    {
        if (NoDsn) return;
        await using var source = await PreparedSourceAsync();

        await using var root = await RlsTestFixture.OpenRootAsync(source);
        Assert.Equal(2, await CountAsync(root.Connection));
    }

    /// <summary>
    /// GUC təyin edilməmiş bağlantı FAIL-CLOSED-dur: heç nə görmür.
    /// Əks halda «scope qoymağı unutmaq» bütün şirkətləri açardı.
    /// </summary>
    [Fact]
    public async Task A_connection_without_scope_sees_nothing()
    {
        if (NoDsn) return;
        await using var source = await PreparedSourceAsync();

        await using var raw = await RlsTestFixture.OpenNoScopeAsync(source);
        Assert.Equal(0, await CountAsync(raw));
    }

    // ───────────────────────── INSERT/UPDATE (WITH CHECK qolu) ─────────────────────────

    /// <summary>
    /// A sessiyası B adına sətir YAZA bilmir. <c>USING</c> oxunu, <c>WITH CHECK</c> isə yazını
    /// qoruyur — ikisi ayrı qapıdır, ona görə ayrıca sübut olunur.
    /// </summary>
    [Fact]
    public async Task Rls_policy_blocks_cross_tenant_insert()
    {
        if (NoDsn) return;
        await using var source = await PreparedSourceAsync();

        await using var a = await RlsTestFixture.OpenScopeAsync(source, RlsTestFixture.TenantA);
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO rls_test.fines (tenant_id, amount) VALUES (@t, 999.00)", a.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = RlsTestFixture.TenantB;

        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Equal("42501", ex.SqlState);   // insufficient_privilege — RLS policy pozuntusu

        await using var root = await RlsTestFixture.OpenRootAsync(source);
        Assert.Equal(2, await CountAsync(root.Connection));   // sətir HƏQİQƏTƏN yazılmayıb
    }

    /// <summary>
    /// Sətri BAŞQA şirkətə «köçürmək» də bağlıdır: <c>UPDATE … SET tenant_id = B</c>
    /// <c>WITH CHECK</c> qolunda dayanır. Bu, ən sakit sızma yoludur — sətir oxunur (öz
    /// şirkətidir), amma yeni dəyər yad şirkətə aiddir.
    /// </summary>
    [Fact]
    public async Task A_row_cannot_be_moved_to_another_tenant()
    {
        if (NoDsn) return;
        await using var source = await PreparedSourceAsync();

        await using var a = await RlsTestFixture.OpenScopeAsync(source, RlsTestFixture.TenantA);
        await using var cmd = new NpgsqlCommand(
            "UPDATE rls_test.fines SET tenant_id = @b WHERE tenant_id = @a", a.Connection);
        cmd.Parameters.Add("@a", NpgsqlDbType.Uuid).Value = RlsTestFixture.TenantA;
        cmd.Parameters.Add("@b", NpgsqlDbType.Uuid).Value = RlsTestFixture.TenantB;

        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Equal("42501", ex.SqlState);
    }

    /// <summary>
    /// Yad şirkətin sətrini SİLMƏK sükutla «0 sətir» qaytarır — sətir toxunulmaz qalır.
    /// (Xəta atılmır, çünki policy sətri sadəcə GÖRÜNMƏZ edir; vacib olan sətrin sağ qalmasıdır.)
    /// </summary>
    [Fact]
    public async Task Cross_tenant_delete_touches_nothing()
    {
        if (NoDsn) return;
        await using var source = await PreparedSourceAsync();

        await using (var a = await RlsTestFixture.OpenScopeAsync(source, RlsTestFixture.TenantA))
        {
            await using var cmd = new NpgsqlCommand(
                "DELETE FROM rls_test.fines WHERE tenant_id = @t", a.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = RlsTestFixture.TenantB;
            Assert.Equal(0, await cmd.ExecuteNonQueryAsync());
        }

        await using var root = await RlsTestFixture.OpenRootAsync(source);
        Assert.Equal(1, await CountAsync(root.Connection, "tenant_id = @t", RlsTestFixture.TenantB));
    }
}
