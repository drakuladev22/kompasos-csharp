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
// Səbəb: paketin qalan hissəsi (DPAPI, reyestr, COM) yalnız Windows-da qaça bilir.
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
}
