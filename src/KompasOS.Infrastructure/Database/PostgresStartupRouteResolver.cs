using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// Python `_resolve_startup_route` + `FirstRunSetupUseCase._admin_count`-un birləşmiş C# portu.
///
/// Prioritet ardıcıllığı (Python-a əsasən):
/// 1. Config yoxdur/DSN yoxdur → <see cref="StartupRoute.ConfigMissing"/> (Recovery-ə çıxış)
/// 2. <b>Config-də TenantId yoxdur → <see cref="StartupRoute.SetupWizard"/></b> (aşağıya bax)
/// 3. Postgres cavab verir, amma cədvəl yoxdur (SQLSTATE 42P01) → <see cref="StartupRoute.SchemaMissing"/>
/// 4. Aktiv ROOT+CEO işçi sayı = 0 → <see cref="StartupRoute.SetupWizard"/>
/// 5. Əks halda → <see cref="StartupRoute.Login"/>
///
/// <para>
/// <b>2-ci addım NİYƏ ƏLAVƏ EDİLDİ:</b> əvvəl TenantId yoxdursa <c>@tenantId::uuid IS NULL</c>
/// ilə Root scope-a düşülürdü və BÜTÜN tenant-lərin ROOT/CEO-ları sayılırdı. Say &gt; 0 çıxdığı
/// üçün <see cref="StartupRoute.Login"/> qaytarılırdı — halbuki
/// <c>Argon2PasswordAuthenticator</c> eyni şəraitdə (cross-tenant giriş riskinə görə)
/// HƏR girişi fail-closed rədd edir. Yəni iki komponent əks qərar verirdi və istifadəçi
/// açıq login ekranında sonsuz «giriş alınmadı» dövrəsinə düşürdü.
/// Tenant seçilməyibsə düzgün cavab sazlama axınıdır, login yox.
/// </para>
/// </summary>
public sealed class PostgresStartupRouteResolver : IStartupRouteResolver
{
    private readonly IConfigManager _config;
    private readonly ILogger<PostgresStartupRouteResolver> _log;

    // SQLSTATE 42P01 = undefined_table (Python `_UNDEFINED_TABLE`)
    private const string UndefinedTable = "42P01";
    // Sxem-adaptiv: positions cədvəlində rol sütunu adı fərqli ola bilər
    // (role_code / role / system_role). Bir dəfə discovery + cached SQL.
    private string? _cachedSql;
    private readonly SemaphoreSlim _sqlGate = new(1, 1);

    public PostgresStartupRouteResolver(IConfigManager config, ILogger<PostgresStartupRouteResolver> log)
    {
        _config = config;
        _log = log;
    }

    private async Task<string?> GetOrDiscoverSqlAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_cachedSql is not null) return _cachedSql;
        await _sqlGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cachedSql is not null) return _cachedSql;
            var cols = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var d = new NpgsqlCommand(
                "SELECT column_name FROM information_schema.columns WHERE table_schema='kompasos' AND table_name='positions'", conn))
            await using (var r = await d.ExecuteReaderAsync(ct).ConfigureAwait(false))
                while (await r.ReadAsync(ct).ConfigureAwait(false)) cols.Add(r.GetString(0));

            // `code` NAMİZƏD SİYAHISINDA OLMALIDIR: canlı `kompasos.positions` cədvəlində
            // `role_code`/`role`/`system_role` sütunlarının HEÇ BİRİ YOXDUR — rol məhz
            // `code`-dadır (ROOT, CEO, SATICI…). O olmadan bu metod `null` qaytarırdı və
            // başlanğıc marşrutu admin sayını YOXLAMADAN «Login»-ə düşürdü: yəni sistemdə
            // heç bir admin olmasa belə Setup Wizard HEÇ VAXT açılmırdı.
            // Eyni düzəliş `PositionSchemaResolver`-də artıq var idi; bu həlledici gözdən qaçmışdı.
            var roleCol = cols.Contains("role_code") ? "role_code"
                : cols.Contains("role") ? "role"
                : cols.Contains("system_role") ? "system_role"
                : cols.Contains("code") ? "code" : null;
            if (roleCol is null) return null;

            _cachedSql = $@"
                SELECT COUNT(*)
                FROM kompasos.employees e
                LEFT JOIN kompasos.positions p ON p.id = e.position_id
                WHERE e.is_active = TRUE
                  AND (@tenantId::uuid IS NULL OR e.tenant_id = @tenantId)
                  AND p.{roleCol} IS NOT NULL
                  AND UPPER(p.{roleCol}) IN ('ROOT', 'CEO')";
            return _cachedSql;
        }
        finally { _sqlGate.Release(); }
    }

    public async Task<StartupRoute> ResolveAsync(CancellationToken cancellationToken = default)
    {
        var cfg = await _config.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn))
        {
            _log.LogWarning("Config və ya PostgresDsn yoxdur — ConfigMissing route.");
            return StartupRoute.ConfigMissing;
        }

        // ─────────────────────────────────────────────────────────────────────────
        // BUG FIX — «LOGIN EKRANI AÇILIR, AMMA HEÇ KİM GİRƏ BİLMİR» ÇIXILMAZI
        //
        // Bu resolver ilə `Argon2PasswordAuthenticator` `TenantId` null olduqda ƏKS
        // qərar verirdi:
        //   • resolver: `@tenantId` NULL göndərib Root scope-a düşürdü, BÜTÜN tenant-lərdə
        //     ROOT/CEO sayırdı, sayı > 0 tapıb `Login` qaytarırdı;
        //   • authenticator: tenant təyin olunmayıbsa cross-tenant giriş riskinə görə
        //     HƏR girişi fail-closed rədd edirdi.
        // Nəticə: istifadəçi login ekranını görürdü, düzgün ad/parol yazırdı və hər dəfə
        // rədd cavabı alırdı — «Root/Developer hesabına giriş işləmir» şikayətinin
        // KÖK SƏBƏBİ məhz budur (canlı config-də `TenantId = NULL` təsdiqlənib).
        //
        // Login sübut olunmuş şəkildə MÜMKÜN olmadığına görə ora yönləndirmək yanlışdır:
        // quraşdırma hələ bir şirkətə bağlanmayıb, deməli sazlama axını lazımdır.
        // ─────────────────────────────────────────────────────────────────────────
        if (cfg.TenantId is not Guid)
        {
            _log.LogCritical(
                "STARTUP_NO_TENANT — config-də TenantId yoxdur. Login mümkün deyil " +
                "(authenticator fail-closed rədd edir), ona görə SetupWizard route-una yönləndirilir. " +
                "Düzəliş: `--onboard-config` rejimini KOMPASOS_ONBOARD_TENANT_ID dəyəri ilə işə salın.");
            return StartupRoute.SetupWizard;
        }

        try
        {
            // Y-15: `new NpgsqlConnection(connStr)` Npgsql-in AYRI, bağlantı sətrinə görə
            // açılan implicit hovuzunu işə salırdı — yəni mərkəzi hovuzdan KƏNAR, büdcəyə
            // daxil olmayan üçüncü sessiya mənbəyi. Açılış anında (ən çox bağlantı tələb olunan
            // an) bu, pooler kvotasına gizli əlavə idi. İndi hamı eyni hovuzdan içir.
            var source = await NpgsqlDataSourceProvider.For(_config).RequireAsync(cancellationToken).ConfigureAwait(false);
            await using var conn = await source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

            var sql = await GetOrDiscoverSqlAsync(conn, cancellationToken).ConfigureAwait(false);
            if (sql is null)
            {
                // Positions cədvəlində rol sütunu tapılmadı — admin sayını təsdiqləyə bilmirik.
                // Fail-open Login-ə düş (Python fallback davranışı).
                _log.LogWarning("positions cədvəlində rol sütunu (role_code/role/system_role/code) tapılmadı — Login fallback.");
                return StartupRoute.Login;
            }

            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                cfg.TenantId is Guid tid ? tid : (object)DBNull.Value;

            var count = Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            _log.LogInformation("Admin (ROOT/CEO) sayı: {Count} (tenant={Tenant})",
                count, cfg.TenantId?.ToString() ?? "root-scope");

            return count == 0 ? StartupRoute.SetupWizard : StartupRoute.Login;
        }
        catch (PostgresException px) when (px.SqlState == UndefinedTable)
        {
            _log.LogError(px, "Cədvəllər yoxdur (42P01) — SchemaMissing route.");
            return StartupRoute.SchemaMissing;
        }
        catch (Npgsql.NpgsqlException ex)
        {
            // Senior review #11+#30 fix: DB down halında Login-ə fallback etsək istifadəçi
            // "istifadəçi adı yanlışdır" mesajı ilə login loop-da qalır (əsl səbəbi bilmir).
            // Konnektivitə xətası → ConfigMissing route (Recovery ekranına yönləndirir);
            // digər xətalar (permission, timeout və s.) yenə Login-ə düşür.
            var isConnectivity = ex is Npgsql.PostgresException px && px.SqlState is { } state
                    && state.StartsWith("08")
                || ex.InnerException is System.Net.Sockets.SocketException
                                     or System.IO.IOException;
            if (isConnectivity)
            {
                _log.LogCritical(ex, "Startup route: DB CONNECTIVITY XƏTASI — ConfigMissing route (Recovery).");
                return StartupRoute.ConfigMissing;
            }
            _log.LogError(ex, "Startup route: naməlum DB xətası — Login-ə fallback.");
            return StartupRoute.Login;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Startup route: naməlum xəta — Login-ə fallback.");
            return StartupRoute.Login;
        }
    }
}
