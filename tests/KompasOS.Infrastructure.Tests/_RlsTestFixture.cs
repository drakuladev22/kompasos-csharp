using System;
using System.IO;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Infrastructure.Database;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Batch C RLS integration test-lərinin ortaq quraşdırma helper-i.
/// <para>
/// <b>Niyə Testcontainers əlavə edilmədi:</b> layihənin cari test paketi rəftarı
/// <c>KOMPASOS_TEST_PG_DSN</c> opt-in gate-idir (bax <see cref="SupabaseAuditLogTenantIdTests"/>,
/// <see cref="SupabaseFineRepositoryTests"/>). CI-nin ayrıca Postgres provision etdiyi
/// pattern artıq mövcuddur; Testcontainers əlavə etmək Docker daemon və WDAC container
/// icra tələbi gətirir. Mövcud opt-in axını dublikat etməmək üçün eyni env-var gate seçildi.
/// </para>
/// <para>
/// <b>Niyə <c>rls_test</c> schema-sı (yox real <c>kompasos.fines</c>):</b> production
/// sxemasına RLS tətbiqi Python installer-in məsuliyyətidir (CLAUDE.md §7 — DB-ni port
/// idarə etmir). Test-lər öz namespace-ində minimal fines-vari cədvəl qaldırır ki, real
/// audit_logs/fines/employees sətrlərinə toxunmasın və RLS naxışının struktur zəmanətini
/// təcrid halda sübut etsin. <c>FORCE ROW LEVEL SECURITY</c> təyin edildiyi üçün seed və
/// reset əməliyyatları <see cref="OpenRootAsync"/> (is_master=true) altından keçir —
/// belə hal həqiqi vendor axınının vasitəçisini imitasiya edir.
/// </para>
/// </summary>
public static class RlsTestFixture
{
    /// <summary>Test DSN-i (yoxdursa test-lər opt-in erkən <c>return</c> ilə keçir).</summary>
    public static string? Dsn => Environment.GetEnvironmentVariable("KOMPASOS_TEST_PG_DSN");

    /// <summary>Deterministik iki tenant ID-si — test-lər arasında ortaq referens.</summary>
    public static readonly Guid TenantA = new("11111111-1111-1111-1111-111111111111");
    public static readonly Guid TenantB = new("22222222-2222-2222-2222-222222222222");

    public static NpgsqlDataSource CreateDataSource() =>
        NpgsqlDataSource.Create(DsnConverter.ToNpgsql(Dsn!));

    /// <summary>
    /// RLS test schema-sını qaldırır (idempotent). <c>rls_setup.sql</c> faylını oxuyub icra edir.
    /// Yalnız DDL (CREATE FUNCTION, CREATE TABLE, ALTER, CREATE POLICY) — RLS bu əməliyyatları
    /// bloklamır, ona görə xam bağlantı yetərlidir.
    /// </summary>
    public static async Task ApplySchemaAsync(NpgsqlDataSource source)
    {
        await EnsureRoleIsSubjectToRlsAsync(source).ConfigureAwait(false);

        var sql = LoadSetupSql();
        await using var conn = await source.OpenConnectionAsync().ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// FAIL-LOUD: bağlantı rolu RLS-i KEÇİRSƏ testlər dayanır.
    /// <para>
    /// <b>Niyə lazım oldu:</b> superuser (və <c>BYPASSRLS</c> rolu) policy-ni tamamilə keçir —
    /// <c>ALTER TABLE … FORCE ROW LEVEL SECURITY</c> belə ona təsir etmir (FORCE yalnız cədvəl
    /// SAHİBİNİ policy-yə tabe edir). Postgres konteynerinin <c>POSTGRES_USER</c> hesabı isə
    /// superuser-dir. Belə rol altında «cross-tenant oxu bağlıdır» testləri MƏNASIZDIR: ya
    /// sınır, ya da — assertion zəif olsa — YAŞIL YALAN verir.
    /// </para>
    /// <para>
    /// Bu yoxlama sükutlu keçidə imkan vermir: səbəb dərhal, açıq mətnlə deyilir.
    /// </para>
    /// </summary>
    public static async Task EnsureRoleIsSubjectToRlsAsync(NpgsqlDataSource source)
    {
        await using var conn = await source.OpenConnectionAsync().ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "SELECT current_user, rolsuper OR rolbypassrls FROM pg_roles WHERE rolname = current_user", conn);
        await using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false);

        if (!await r.ReadAsync().ConfigureAwait(false))
            throw new InvalidOperationException(
                "RLS testləri: cari rol `pg_roles`-də tapılmadı — bağlantı gözlənilməz vəziyyətdədir.");

        var role = r.GetString(0);
        if (r.GetBoolean(1))
            throw new InvalidOperationException(
                $"RLS testləri `{role}` rolu altında işlədilə BİLMƏZ: bu rol superuser və ya "
                + "BYPASSRLS daşıyır, yəni policy-ni tamamilə keçir və nəticələr heç nə sübut etmir. "
                + "KOMPASOS_TEST_PG_DSN-i imtiyazsız rola yönəldin (CI-də `rls_app` — bax "
                + ".github/workflows/testcontainers-postgres.yml).");
    }

    private static string LoadSetupSql()
    {
        // SQL faylı `Content` olaraq output-a kopyalanır (csproj-da <Content Include>).
        // Fail-loud: fayl yoxdursa test setup sükutla keçməsin.
        var baseDir = AppContext.BaseDirectory;
        var candidate = Path.Combine(baseDir, "rls_setup.sql");
        if (File.Exists(candidate)) return File.ReadAllText(candidate);

        // Fallback: mənbə koduna nisbətdən (dev-də csproj kopyalamadan işlədikdə).
        var srcCandidate = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "rls_setup.sql"));
        if (File.Exists(srcCandidate)) return File.ReadAllText(srcCandidate);

        throw new FileNotFoundException(
            $"rls_setup.sql tapılmadı — {candidate} və {srcCandidate} yoxlandı.", candidate);
    }

    /// <summary>Test cədvəlini bütün tenant-lardan təmizləyir. Master scope altından işləyir
    /// (FORCE RLS aktiv olduğu üçün xam bağlantı DELETE-i sıfır sətir təsir edəcək).</summary>
    public static async Task ResetFinesTableAsync(NpgsqlDataSource source)
    {
        await using var session = await OpenRootAsync(source).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand("DELETE FROM rls_test.fines", session.Connection);
        await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>Seed: iki tenant üçün bir-bir fine sətri INSERT edir (Master scope altından).</summary>
    public static async Task SeedTwoTenantsAsync(NpgsqlDataSource source)
    {
        await using var session = await OpenRootAsync(source).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO rls_test.fines (id, tenant_id, amount) VALUES " +
            "(gen_random_uuid(), @a, 100.00), " +
            "(gen_random_uuid(), @b, 200.00)", session.Connection);
        cmd.Parameters.Add("@a", NpgsqlDbType.Uuid).Value = TenantA;
        cmd.Parameters.Add("@b", NpgsqlDbType.Uuid).Value = TenantB;
        await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>Tenant scope-lu wrapper — RLS policy-ə tabe sessiya.</summary>
#pragma warning disable CS0618 // ForTests: test-lər üçün deterministik seed
    public static Task<TenantScopedNpgsqlSession> OpenScopeAsync(NpgsqlDataSource source, Guid tenantId)
        => source.OpenScopedAsync(TenantScope.ForTests(tenantId));
#pragma warning restore CS0618

    /// <summary>Master (vendor) scope-lu wrapper — RLS policy-nin OR qolu açılır.</summary>
    public static Task<TenantScopedNpgsqlSession> OpenRootAsync(NpgsqlDataSource source)
        => source.OpenScopedAsync(TenantScope.Root);

    /// <summary>
    /// GUC-suz (heç bir scope təyin edilməmiş) xam bağlantı — fail-closed davranışı yoxlamaq üçün.
    /// Manual olaraq GUC-ları boş dəyərə reset edir — pooled bağlantıda əvvəlki icarədən qalıq
    /// GUC olsa nəticə çirklənəcəkdi (baxmayaraq ki, Npgsql pool default DISCARD ALL göndərir).
    /// </summary>
    public static async Task<NpgsqlConnection> OpenNoScopeAsync(NpgsqlDataSource source)
    {
        var conn = await source.OpenConnectionAsync().ConfigureAwait(false);
        try
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT set_config('app.tenant_id', '', true), set_config('app.is_master', 'false', true)", conn);
            await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
            return conn;
        }
        catch
        {
            await conn.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
