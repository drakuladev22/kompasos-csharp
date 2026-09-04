using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 3 — <see cref="IEmployeeCredentialsStore"/> tenant DB üzərində.
/// Sütunlar SPEC-in <c>employees</c> sxemasına uyğundur.
/// <para>
/// <b>Wave 8 B3 tenant izolyasiyası:</b> PIN hash / lockout sayğacları hər tenant üçün
/// AYRICA scope edilir — eyni <c>employee_id</c>-nin müxtəlif tenant-lərdə görünə bilməsi
/// halına qarşı (kadr köçürməsi, test data). Yeni TenantScope overload-ları
/// <see cref="TenantScopedNpgsqlSession"/> ilə <c>app.tenant_id</c> GUC-ını qurur — SQL
/// tərəfindəki <c>(@tenantId::uuid IS NULL OR tenant_id = @tenantId)</c> filtri ilə birgə
/// defense-in-depth. Köhnə imzalar backwards-compat üçün saxlanılır və <see cref="TenantScope.Root"/>
/// scope-una düşür.
/// </para>
///
/// <para>
/// <b>FAZA 6 / K-02 — SXEM SÜRÜŞMƏSİ DÜZƏLDİLDİ.</b> Sorğular <c>failed_pin_attempts</c> və
/// <c>totp_secret</c> sütunlarını işlədirdi; canlı sxemdə (schema-snapshot.json,
/// <c>kompasos.employees</c> 34 sütun) birincinin adı <c>pin_failed_attempts</c>-dir,
/// ikincisi isə ÜMUMİYYƏTLƏ YOXDUR. Nəticə: <c>SELECT</c> Postgres <c>42703</c> atırdı və
/// <b>kiosk PIN autentifikasiyası tamamilə çökürdü</b> — işçi terminala girə bilmirdi.
/// </para>
///
/// <para>
/// <b>TOTP niyə həmişə <c>null</c>-dur.</b> Canlı sxemdə 2FA sirrini saxlayacaq sütun yoxdur.
/// Uydurma sütun ƏLAVƏ EDİLMİR (bu port DDL yazmır) və istisna SÜKUTLA UDULMUR — sadəcə
/// <see cref="EmployeeCredentials.TotpSecret"/> <c>null</c> qaytarılır.
/// <c>PinAuthUseCase:124</c> bunu «2FA qurulmayıb» kimi oxuyur: <c>TotpRequired</c> qolu
/// atlanır, PIN düz olduqda giriş uğurlu sayılır. Bu, sxemin faktiki vəziyyətinin dürüst
/// əksidir — «TOTP var, amma yoxlaya bilmirik» kimi fail-open DEYİL. Sütun DDL ilə əlavə
/// olunanda burada yeganə dəyişiklik <see cref="SelectSql"/>-ə sütunun qayıtmasıdır.
/// </para>
///
/// <para>
/// <c>pin_failed_attempts</c> canlıda <c>smallint</c>-dir — parametr də
/// <see cref="NpgsqlDbType.Smallint"/> göndərilir ki, implicit cast-a güvənilməsin.
/// </para>
/// </summary>
public sealed class SupabaseEmployeeCredentialsStore : TenantScopedRepositoryBase, IEmployeeCredentialsStore
{
    /// <summary>
    /// Kredensial oxusu — sütun adları canlı sxemə kilidlənib (test bunu yoxlayır).
    /// <c>(@tenantId::uuid IS NULL OR tenant_id = @tenantId)</c>: Root scope halında filter
    /// atılır (vendor cross-tenant diaqnostika); adi scope halında sərt filter.
    /// </summary>
    public const string SelectSql = @"
        SELECT id, pin_hash, pin_failed_attempts, pin_locked_until, is_active
          FROM kompasos.employees
         WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)";

    /// <summary>
    /// Uğursuz cəhd sayğacının yazısı. WHERE-də tenant filter var — cross-tenant
    /// <c>employee_id</c> kollisiyası halında yanlış sətrə toxunmur (SEC-008 fail-closed).
    /// </summary>
    public const string UpdateAttemptsSql = @"
        UPDATE kompasos.employees
           SET pin_failed_attempts = @f, pin_locked_until = @l
         WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)";

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseEmployeeCredentialsStore> _log;

    public SupabaseEmployeeCredentialsStore(IConfigManager config, ILogger<SupabaseEmployeeCredentialsStore> log)
    {
        _config = config;
        _log = log;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
            {
                // Senior review #36 fix: null qaytarma "hesab tapılmadı" ilə "DSN yoxdur"-u
                // qarışdırırdı → kiosk "hesab deaktiv" səhv mesajı verirdi. Log CRITICAL
                // ki, operator konkret səbəbi tapa bilsin (config vs employee yoxluğu).
                _log.LogCritical("EMPLOYEE_CREDS_STORE_NO_DSN — config və ya PostgresDsn yoxdur. "
                    + "Bu, 'hesab tapılmadı' DEYİL — konfiqurasiya problemi.");
                return null;
            }
        return src;
    }

    // Köhnə imza — Root scope-a düşür (Wave 8 B3-dən əvvəlki çağırış yerləri hələ mövcuddur).
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<EmployeeCredentials?> GetAsync(Guid employeeId, CancellationToken cancellationToken = default) =>
        GetAsync(TenantScope.Root, employeeId, cancellationToken);

    public async Task<EmployeeCredentials?> GetAsync(TenantScope tenantScope, Guid employeeId, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SelectSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await r.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
        return new EmployeeCredentials(
            EmployeeId: r.GetGuid(0),
            PinHash: r.IsDBNull(1) ? null : r.GetString(1),
            // TotpSecret: canlı sxemdə saxlanacaq sütun yoxdur → «2FA qurulmayıb».
            // Bax sinif şərhi — bu, sükutlu udma DEYİL, sxemin dürüst əksidir.
            TotpSecret: null,
            FailedAttempts: r.IsDBNull(2) ? 0 : r.GetInt16(2),
            LockedUntilUtc: r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3),
            IsDeactivated: !r.GetBoolean(4));
    }

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task UpdateAttemptsAsync(Guid employeeId, int failedAttempts, DateTimeOffset? lockedUntilUtc, CancellationToken cancellationToken = default) =>
        UpdateAttemptsAsync(TenantScope.Root, employeeId, failedAttempts, lockedUntilUtc, cancellationToken);

    public async Task UpdateAttemptsAsync(TenantScope tenantScope, Guid employeeId, int failedAttempts, DateTimeOffset? lockedUntilUtc, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        // Sükutlu `return` = uğursuz PIN cəhdi sayğacı HEÇ VAXT artmır → kilidləmə işləmir,
        // yəni brute-force qapısı açıq qalır. Fail-closed: açıq istisna.
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — PIN cəhd sayğacı yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(UpdateAttemptsSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = employeeId;
        // smallint sütun — dəyəri diapazona sıxırıq ki, saysız uğursuz cəhd `22003`
        // (numeric overflow) ilə sayğac yazısını tamamilə bloklamasın.
        cmd.Parameters.Add("@f", NpgsqlDbType.Smallint).Value =
            (short)Math.Clamp(failedAttempts, 0, short.MaxValue);
        cmd.Parameters.Add("@l", NpgsqlDbType.TimestampTz).Value = (object?)lockedUntilUtc ?? DBNull.Value;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
