using System;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Infrastructure.Database;
using Npgsql;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <see cref="TenantScopedNpgsqlSession"/> real Postgres üzərində smoke.
/// <para>
/// <b>Niyə real DB tələb olunur:</b> <c>set_config</c>/<c>current_setting</c> semantikası
/// yalnız Postgres runtime-ında yoxlanıla bilər — mock connection burada heç nə sübut etmir
/// (CLAUDE.md-in "real Postgres" tələbi, §7). GUC-ların NULL/BOOLEAN sentinel-i və
/// pool-a qayıdışda avtomatik reset xüsusiyyəti də Testcontainers səviyyəsindəki qapını
/// tələb edir; unit-in özü isə yalnız "wrapper deyilən GUC-ları TÖRƏTDİ" davranışını təsdiq edir.
/// </para>
/// <para>
/// <b>Skip strategiyası:</b> layihədə <c>xunit</c> 2.5.3 istifadə olunur — atributun
/// <c>Skip</c> sahəsi kompilyasiya-zamanı SABİT olmalıdır (bax <see cref="SupabaseFineRepositoryTests"/>
/// başlığındakı eyni izah). <c>KOMPASOS_TEST_PG_DSN</c> yoxdursa test erkən <c>return</c>
/// edir, nəticədə "Passed" görünür və baseline yaşıl sayı azalmır.
/// </para>
/// </summary>
// CI: `Integration tests (Postgres RLS)` iş axını Linux-da MƏHZ bu trait-i süzür.
// Şərt: sinif BOŞ Postgres-də işləməlidir — lazım olan cədvəlləri ÖZÜ qurur və
// `kompasos.*` production sxemasına dəymir. Sxemə ehtiyacı olanlar
// `Requires=KompasosSchema` daşıyır və bu job-da süzülür.
[Trait("Requires", "Postgres")]
public sealed class TenantScopedNpgsqlSessionTests
{
    private static readonly string? Dsn = Environment.GetEnvironmentVariable("KOMPASOS_TEST_PG_DSN");

    private static NpgsqlDataSource CreateSource() =>
        NpgsqlDataSource.Create(DsnConverter.ToNpgsql(Dsn!));

    [Fact]
    public async Task Session_SetsTenantConfig_OnOpen()
    {
        if (string.IsNullOrWhiteSpace(Dsn)) return;

        var tenantId = Guid.NewGuid();
#pragma warning disable CS0618 // ForTests: real login yerinə deterministik seed
        var scope = TenantScope.ForTests(tenantId);
#pragma warning restore CS0618

        await using var source = CreateSource();
        await using var session = await source.OpenScopedAsync(scope);

        await using var cmd = new NpgsqlCommand(
            "SELECT current_setting('app.tenant_id', true), current_setting('app.is_master', true)",
            session.Connection);
        await using var r = await cmd.ExecuteReaderAsync();
        Assert.True(await r.ReadAsync());
        Assert.Equal(tenantId.ToString(), r.GetString(0));
        Assert.Equal("false", r.GetString(1));
    }

    [Fact]
    public async Task Session_RootScope_SetsIsMasterTrue()
    {
        if (string.IsNullOrWhiteSpace(Dsn)) return;

        await using var source = CreateSource();
        await using var session = await source.OpenScopedAsync(TenantScope.Root);

        await using var cmd = new NpgsqlCommand(
            "SELECT current_setting('app.tenant_id', true), current_setting('app.is_master', true)",
            session.Connection);
        await using var r = await cmd.ExecuteReaderAsync();
        Assert.True(await r.ReadAsync());
        // NULL tenant_id → current_setting boş sətir qaytarır (NULLIF ilə current_tenant_id()
        // funksiyasında UUID NULL-a çevrilir; bu test yalnız RAW GUC-u yoxlayır).
        Assert.Equal(string.Empty, r.GetString(0));
        Assert.Equal("true", r.GetString(1));
    }

    [Fact]
    public async Task Session_Disposed_ConnectionClosed()
    {
        if (string.IsNullOrWhiteSpace(Dsn)) return;

        var tenantId = Guid.NewGuid();
#pragma warning disable CS0618
        var scope = TenantScope.ForTests(tenantId);
#pragma warning restore CS0618

        await using var source = CreateSource();
        NpgsqlConnection captured;
        await using (var session = await source.OpenScopedAsync(scope))
        {
            captured = session.Connection;
            Assert.Equal(System.Data.ConnectionState.Open, captured.State);
        }
        // DisposeAsync bağlantını hovuza qaytardıqdan sonra state Closed olur.
        Assert.Equal(System.Data.ConnectionState.Closed, captured.State);
    }
}
