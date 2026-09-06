using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Application.Licensing;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 3.11 — <see cref="ILicenseTenantRepository"/>-nin <c>kompasos.license_tenants</c>
/// üzərində real implementasiyası.
///
/// <para>
/// <b>NİYƏ SONRADAN YAZILDI.</b> Bu portun <c>src/</c> altında HEÇ BİR implementasiyası yox idi
/// — yalnız Core interfeys tərifi və test double-ları. Nəticədə <see cref="LicenseStatusUseCase"/>
/// qurula bilmirdi, o da UI-dan heç vaxt istifadə olunmurdu: yəni lisenziya HEÇ YERDƏ
/// yoxlanılmırdı. Müştəri abunəni dayandırsa belə proqram işləməyə davam edirdi — sahibkarın
/// monetizasiya zənciri faktiki olaraq YOX idi.
/// </para>
///
/// <para>
/// <b>Cədvəl müştərinin ÖZ bazasındadır</b> (canlı sxemdə mövcuddur, 20 sütun) — vendor mərkəzi
/// DB-si və ya mTLS API-si TƏLƏB OLUNMUR. Sətri vendor yazır (<c>provision-tenant.ps1</c>),
/// tenant isə YALNIZ oxuyur: portda <c>set_status</c> metodu QƏSDƏN yoxdur.
/// </para>
///
/// <para>
/// <b>Sxem uyğunlaşdırması.</b> DB sütunları ilə <see cref="LicenseTenantRecord"/> arasında:
/// </para>
/// <list type="bullet">
///   <item><c>expires_at</c> → <c>ExpiresAt</c>; NULL olduqda <c>next_payment_date</c>-ə düşür.</item>
///   <item><c>grace_period_days</c> (smallint, CHECK 0..30) → <c>GraceDays</c>.</item>
///   <item><c>status = 'DEAKTIV'</c> → <c>IsBlockedByVendor</c>
///         (<c>kompasos.license_status</c>: AKTIV / ODENIS_GOZLENILIR / DEAKTIV).</item>
///   <item><c>last_payment_date</c> → <c>LastPaymentAt</c>.</item>
/// </list>
///
/// <para>
/// <b>Hər iki tarix NULL olarsa bloklamırıq.</b> Bu, «qoruma öz istifadəçisini cəzalandırmır»
/// qərarıdır: boş tarix VENDOR-un konfiqurasiya buraxılışıdır, müştərinin təqsiri deyil.
/// Belə halda status Aktiv sayılır, lakin <c>LICENSE_NO_EXPIRY</c> ilə xəbərdarlıq loglanır ki,
/// sahibkar sətri düzəltsin. Sükutla sonsuz lisenziya vermək DƏ, müştərini səbəbsiz bloklamaq
/// DA yanlış olardı — birincisi görünməz qalır, ikincisi isə işi dayandırır.
/// </para>
/// </summary>
public sealed class SupabaseLicenseTenantRepository : TenantScopedRepositoryBase, ILicenseTenantRepository
{
    /// <summary>
    /// Tarix verilməyəndə istifadə olunan «uzaq gələcək». <see cref="DateTimeOffset.MaxValue"/>
    /// SEÇİLMƏDİ: <c>LicenseStatus.Evaluate</c> ona <c>graceDays</c> əlavə edir və daşma
    /// (<see cref="ArgumentOutOfRangeException"/>) verərdi.
    /// </summary>
    private static readonly DateTimeOffset NoExpirySentinel =
        new(2999, 12, 31, 0, 0, 0, TimeSpan.Zero);

    private const string BlockedStatus = "DEAKTIV";

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseLicenseTenantRepository> _log;
    private bool? _tableExists;

    public SupabaseLicenseTenantRepository(
        IConfigManager config, ILogger<SupabaseLicenseTenantRepository> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<LicenseTenantRecord?> GetAsync(
        Guid tenantId, CancellationToken cancellationToken = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        AssertTenantScope(scope);

        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
        {
            // DSN hələ yoxdur (bootstrap) — `null` qaytarırıq. Çağıran (`LicenseStatusUseCase`)
            // bunu «sətir tapılmadı» kimi görür; bloklama qərarı YUXARIDA verilir, burada yox.
            _log.LogDebug("Lisenziya sətri oxunmadı — Postgres DSN konfiqurasiya olunmayıb.");
            return null;
        }

        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        if (!await EnsureTableAsync(session.Connection, cancellationToken).ConfigureAwait(false))
            return null;

        // `status` enum tipidir (`kompasos.license_status`) — Npgsql-də xəritələnməyib, ona görə
        // SQL-də `::text`-ə çevrilir. Əks halda oxu `UnknownTypeException` ilə düşərdi.
        await using var cmd = new NpgsqlCommand(@"
            SELECT tenant_id, expires_at, next_payment_date,
                   grace_period_days, status::text, last_payment_date
            FROM kompasos.license_tenants
            WHERE tenant_id = @t", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;

        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            // Sətir YOXDUR. Bu, «lisenziyasız quraşdırma»dır — qərarı çağıran verir.
            _log.LogWarning(
                "LICENSE_ROW_MISSING tenant={Tenant} — kompasos.license_tenants-də sətir yoxdur.",
                tenantId);
            return null;
        }

        var expiresAtRaw = r.IsDBNull(1) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(1);
        var nextPaymentRaw = r.IsDBNull(2) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(2);
        var graceDays = r.IsDBNull(3) ? 0 : r.GetInt16(3);
        var status = r.IsDBNull(4) ? string.Empty : r.GetString(4);
        var lastPayment = r.IsDBNull(5) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(5);

        DateTimeOffset expiresAt;
        if (expiresAtRaw is DateTimeOffset e)
        {
            expiresAt = e.ToUniversalTime();
        }
        else if (nextPaymentRaw is DateOnly d)
        {
            // `next_payment_date` GÜNDÜR, an deyil — günün SONU götürülür ki, ödəniş günü
            // müştəri hələ işləyə bilsin (səhər saat 00:00-da bloklamaq bir günü oğurlayardı).
            expiresAt = new DateTimeOffset(d.ToDateTime(new TimeOnly(23, 59, 59)), TimeSpan.Zero);
        }
        else
        {
            _log.LogWarning(
                "LICENSE_NO_EXPIRY tenant={Tenant} — `expires_at` və `next_payment_date` hər ikisi " +
                "boşdur. Lisenziya AKTİV sayılır (müştəri bloklanmır), lakin bu, vendor tərəfdə " +
                "düzəldilməli konfiqurasiya buraxılışıdır.", tenantId);
            expiresAt = NoExpirySentinel;
        }

        var blocked = string.Equals(status, BlockedStatus, StringComparison.OrdinalIgnoreCase);
        if (blocked)
            _log.LogWarning("LICENSE_BLOCKED tenant={Tenant} — vendor sətri DEAKTIV işarələyib.", tenantId);

        return new LicenseTenantRecord(
            TenantId: r.GetGuid(0),
            ExpiresAt: expiresAt,
            GraceDays: graceDays,
            IsBlockedByVendor: blocked,
            LastPaymentAt: lastPayment is DateOnly lp
                ? new DateTimeOffset(lp.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
                : null);
    }

    /// <summary>
    /// Cədvəl yoxdursa <c>false</c> — İSTİSNA ATMIR. Digər adapterlərdən fərq QƏSDƏNdir:
    /// lisenziya cədvəlinin yoxluğu köhnə quraşdırmada real haldır və proqramı ÇÖKDÜRMƏMƏLİDİR.
    /// Çağıran `null` görüb öz fail-open/fail-closed qərarını verir.
    /// </summary>
    private async Task<bool> EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists is bool cached) return cached;

        await using var cmd = new NpgsqlCommand(
            "SELECT to_regclass('kompasos.license_tenants') IS NOT NULL", conn);
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        _tableExists = exists;

        if (!exists)
            _log.LogWarning(
                "kompasos.license_tenants cədvəli canlı sxemdə yoxdur — lisenziya yoxlanışı " +
                "aparıla bilmir (quraşdırma lisenziyasız rejimdə qalır).");

        return exists;
    }
}
