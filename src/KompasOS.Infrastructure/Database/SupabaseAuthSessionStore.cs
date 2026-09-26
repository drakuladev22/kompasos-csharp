using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// FAZA 6 / Y-06 — <c>kompasos.auth_sessions</c> üzərində <see cref="IAuthSessionStore"/>.
///
/// <para>
/// <b>Nə sınmışdı:</b> portun HEÇ BİR implementasiyası yox idi. Yeganə
/// <see cref="ISessionManager"/> impl-i <c>InMemorySessionManager</c> idi (proses yaddaşı),
/// onun da produksiyada çağıranı YOX idi — yəni admin paneli sessiyası nə yaradılır, nə
/// yoxlanılır, nə də vaxtı bitirdi. <c>ADMIN_PANEL_SESSION_IDLE_TIMEOUT_MINUTES</c> və
/// <c>ADMIN_PANEL_SESSION_ABSOLUTE_TIMEOUT_HOURS</c> Root parametrləri ölü idi.
/// </para>
///
/// <para>
/// <b>Niyə RAM deyil, Postgres:</b> KompasOS eyni şirkətdə bir neçə terminalda işləyir.
/// RAM store-da hər proses öz sessiya siyahısını saxlayır — yəni «uzaqdan sessiyanı ləğv et»
/// (işdən çıxarılan işçinin açıq qalmış paneli) FİZİKİ olaraq mümkün deyil, restart isə
/// bütün sessiyaları sükutla «etibarsız» edir. Sessiya vəziyyəti paylaşılan həqiqət
/// mənbəyində olmalıdır.
/// </para>
///
/// <para>
/// <b>Açıq token BURADA YOXDUR</b> — yalnız <c>token_hash</c> (SHA-256). Bazaya oxu icazəsi
/// olan biri sətirləri görsə belə, heç bir sessiyanı ələ keçirə bilməz (SPEC SEC-011).
/// </para>
///
/// <para>
/// <b>Sütunlar canlı sxemlə HƏRFƏN uyğundur</b> (schema-snapshot, 14 sütun):
/// <c>id, tenant_id, user_id, token_hash, context, issued_at, expires_at, last_seen_at,
/// absolute_expiry, revoked_at, revoked_by, revocation_reason, machine_name, ip_address</c>.
/// <c>ip_address</c> <c>inet</c>-dir — Npgsql üçün açıq <c>::inet</c> cast-ı ilə yazılır,
/// əks halda parametr <c>text</c> kimi gedər və <c>42804</c> alınardı.
/// </para>
/// </summary>
public sealed class SupabaseAuthSessionStore : TenantScopedRepositoryBase, IAuthSessionStore
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseAuthSessionStore> _log;
    private bool? _tableExists;

    public SupabaseAuthSessionStore(IConfigManager config, ILogger<SupabaseAuthSessionStore> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>Oxu sütunları — SIRA <see cref="Read"/>-in ordinal-larına bağlıdır.</summary>
    public const string SelectColumns = @"
        SELECT id, tenant_id, user_id, token_hash, context,
               issued_at, expires_at, last_seen_at, absolute_expiry,
               revoked_at, revoked_by, revocation_reason, machine_name, ip_address::text
          FROM kompasos.auth_sessions";

    public const string SelectByTokenHashSql = SelectColumns + @"
         WHERE token_hash = @hash AND tenant_id = @tenantId";

    public const string SelectByIdSql = SelectColumns + @"
         WHERE id = @id AND tenant_id = @tenantId";

    /// <summary>
    /// #61 — AÇIQ sessiyalar. Üç şərt SQL-dədir, kodda yox: ləğv olunmamış, mütləq müddəti
    /// keçməmiş və hərəkətsizlik müddəti bitməmiş. Süzgəci kodda etsəydik, illər sonra ekran
    /// minlərlə ölü sətri şəbəkədən keçirərdi.
    /// </summary>
    public const string SelectActiveSql = SelectColumns + @"
         WHERE tenant_id = @tenantId
           AND revoked_at IS NULL
           AND absolute_expiry > @now
           AND expires_at > @now
         ORDER BY last_seen_at DESC";

    /// <summary>
    /// Upsert — issue/touch/revoke hamısı bu yoldan keçir.
    /// <para>
    /// <b>Niyə <c>tenant_id</c> <c>DO UPDATE</c> siyahısında YOXDUR:</b> sessiyanın kirayəçisi
    /// dəyişməzdir. Siyahıya salsaydıq, səhv scope ilə gələn upsert mövcud sətri BAŞQA
    /// kirayəçiyə köçürərdi — cross-tenant sessiya oğurluğu vektoru.
    /// </para>
    /// <para>
    /// <b>Niyə <c>issued_at</c> da yenilənmir:</b> o, auditin «sessiya nə vaxt başladı»
    /// cavabıdır; <c>Touch</c> onu irəli sürsəydi mütləq müddətin başlanğıcı sürüşərdi.
    /// </para>
    /// <para>
    /// <b>Ləğv GERİ QAYTARILMIR (<c>COALESCE</c>):</b> hər yazı sətri əvvəl OXUYUR, sonra bütün
    /// sahələri ilə yazır. Klientin fon «toxunması» sətri ləğvdən ƏVVƏL oxuyub ləğvdən SONRA
    /// yazsaydı, <c>revoked_at = NULL</c> ilə operatorun «Sessiyanı dayandır» qərarını
    /// sükutla silərdi. Ləğv birtərəflidir — bir dəfə yazılan dəyər qalır.
    /// </para>
    /// </summary>
    public const string UpsertSql = @"
        INSERT INTO kompasos.auth_sessions AS cur
            (id, tenant_id, user_id, token_hash, context,
             issued_at, expires_at, last_seen_at, absolute_expiry,
             revoked_at, revoked_by, revocation_reason, machine_name, ip_address)
        VALUES (@id, @tenantId, @userId, @hash, @context,
                @issuedAt, @expiresAt, @lastSeenAt, @absoluteExpiry,
                @revokedAt, @revokedBy, @revocationReason, @machineName, @ipAddress::inet)
        ON CONFLICT (id) DO UPDATE SET
            expires_at        = EXCLUDED.expires_at,
            last_seen_at      = EXCLUDED.last_seen_at,
            revoked_at        = COALESCE(cur.revoked_at, EXCLUDED.revoked_at),
            revoked_by        = COALESCE(cur.revoked_by, EXCLUDED.revoked_by),
            revocation_reason = COALESCE(cur.revocation_reason, EXCLUDED.revocation_reason)";

    public async Task<AuthSession?> GetByTokenHashAsync(
        Guid tenantId, string tokenHash, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tokenHash)) return null;

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;

        var scope = TenantScope.Create(tenantId);
        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, cancellationToken).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(SelectByTokenHashSql, session.Connection);
        cmd.Parameters.Add("@hash", NpgsqlDbType.Text).Value = tokenHash;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await r.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(r) : null;
    }

    public async Task<AuthSession?> GetByIdAsync(
        Guid tenantId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;

        var scope = TenantScope.Create(tenantId);
        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, cancellationToken).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(SelectByIdSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = sessionId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await r.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(r) : null;
    }

    public async Task<IReadOnlyList<AuthSession>> ListActiveAsync(
        Guid tenantId, DateTimeOffset nowUtc, int limit = 200,
        CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return Array.Empty<AuthSession>();

        // Limit sərhədi koda qoyulur: mənfi/nəhəng dəyər sorğunu sındırardı.
        var safeLimit = limit is > 0 and <= 1000 ? limit : 200;

        var scope = TenantScope.Create(tenantId);
        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, cancellationToken).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(
            SelectActiveSql + " LIMIT " + safeLimit.ToString(System.Globalization.CultureInfo.InvariantCulture),
            session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@now", NpgsqlDbType.TimestampTz).Value = nowUtc;

        var rows = new List<AuthSession>();
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false)) rows.Add(Read(r));
        return rows;
    }

    public async Task SaveAsync(AuthSession authSession, CancellationToken cancellationToken = default)
    {
        if (authSession is null) throw new ArgumentNullException(nameof(authSession));

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        // Sükutla `return` ETMİRİK: çağıran «sessiya yazıldı» sanardı və istifadəçi
        // heç vaxt yoxlanılmayan bir tokenlə panelə düşərdi (SEC-011 fail-open).
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — sessiya yazıla bilmədi.");

        var scope = TenantScope.Create(authSession.TenantId);
        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, cancellationToken).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(UpsertSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = authSession.Id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = authSession.TenantId;
        cmd.Parameters.Add("@userId", NpgsqlDbType.Uuid).Value = authSession.UserId;
        cmd.Parameters.Add("@hash", NpgsqlDbType.Text).Value = authSession.TokenHash;
        cmd.Parameters.Add("@context", NpgsqlDbType.Text).Value = ContextToDb(authSession.Context);
        cmd.Parameters.Add("@issuedAt", NpgsqlDbType.TimestampTz).Value = authSession.IssuedAt;
        cmd.Parameters.Add("@expiresAt", NpgsqlDbType.TimestampTz).Value = authSession.ExpiresAt;
        cmd.Parameters.Add("@lastSeenAt", NpgsqlDbType.TimestampTz).Value = authSession.LastSeenAt;
        cmd.Parameters.Add("@absoluteExpiry", NpgsqlDbType.TimestampTz).Value = authSession.AbsoluteExpiry;
        cmd.Parameters.Add("@revokedAt", NpgsqlDbType.TimestampTz).Value =
            (object?)authSession.RevokedAt ?? DBNull.Value;
        cmd.Parameters.Add("@revokedBy", NpgsqlDbType.Uuid).Value =
            (object?)authSession.RevokedBy ?? DBNull.Value;
        cmd.Parameters.Add("@revocationReason", NpgsqlDbType.Text).Value =
            (object?)authSession.RevocationReason ?? DBNull.Value;
        cmd.Parameters.Add("@machineName", NpgsqlDbType.Text).Value =
            (object?)authSession.MachineName ?? DBNull.Value;
        cmd.Parameters.Add("@ipAddress", NpgsqlDbType.Text).Value =
            (object?)authSession.IpAddress ?? DBNull.Value;

        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        // Sıfır sətir = RLS policy-si yazını süzdü (səhv scope) və ya sətir başqa kirayəçidədir.
        // Sükutla keçmək «sessiya ləğv edildi» yalanını yaradardı — məhz uzaqdan ləğvin
        // işləməli olduğu halda.
        if (affected == 0)
            throw new InvalidOperationException(
                $"Sessiya sətri yazılmadı (id={authSession.Id}) — RLS scope uyğunsuzluğu ehtimalı.");
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    /// <summary>
    /// <c>auth_sessions.context</c> CHECK-i mətn dəyərləri gözləyir; enum-un ədədi dəyərini
    /// yazsaydıq <c>23514</c> alardıq və heç bir sessiya yaradıla bilməzdi.
    /// </summary>
    internal static string ContextToDb(SessionContext c) => c switch
    {
        SessionContext.AdminPanel => "ADMIN_PANEL",
        SessionContext.CameraDashboard => "CAMERA_DASHBOARD",
        SessionContext.Kiosk => "KIOSK",
        _ => throw new ArgumentOutOfRangeException(nameof(c), c, "Naməlum sessiya konteksti."),
    };

    internal static SessionContext ContextFromDb(string s) => s switch
    {
        "ADMIN_PANEL" => SessionContext.AdminPanel,
        "CAMERA_DASHBOARD" => SessionContext.CameraDashboard,
        "KIOSK" => SessionContext.Kiosk,
        _ => throw new NotSupportedException($"Naməlum sessiya konteksti DB-dən gəldi: {s}"),
    };

    private static AuthSession Read(NpgsqlDataReader r) => new(
        id: r.GetGuid(0),
        tenantId: r.GetGuid(1),
        userId: r.GetGuid(2),
        tokenHash: r.GetString(3),
        context: ContextFromDb(r.GetString(4)),
        issuedAt: Utc(r.GetFieldValue<DateTimeOffset>(5)),
        expiresAt: Utc(r.GetFieldValue<DateTimeOffset>(6)),
        lastSeenAt: Utc(r.GetFieldValue<DateTimeOffset>(7)),
        absoluteExpiry: Utc(r.GetFieldValue<DateTimeOffset>(8)),
        revokedAt: r.IsDBNull(9) ? null : Utc(r.GetFieldValue<DateTimeOffset>(9)),
        revokedBy: r.IsDBNull(10) ? null : r.GetGuid(10),
        revocationReason: r.IsDBNull(11) ? null : r.GetString(11),
        machineName: r.IsDBNull(12) ? null : r.GetString(12),
        ipAddress: r.IsDBNull(13) ? null : r.GetString(13));

    /// <summary>
    /// <see cref="AuthSession"/> konstruktoru <c>Offset == 0</c> tələb edir. Npgsql
    /// <c>timestamptz</c>-i sessiyanın <c>TimeZone</c> parametrinə görə lokal offset-lə
    /// qaytara bilər — an EYNİdir, amma offset sıfır olmadığı üçün aqreqat istisna atardı.
    /// </summary>
    private static DateTimeOffset Utc(DateTimeOffset value) => value.ToUniversalTime();

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'auth_sessions')", conn);
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        _tableExists = exists;
        if (!exists)
        {
            _log.LogError("kompasos.auth_sessions cədvəli yoxdur — sessiya müddəti tətbiq edilə bilməz.");
            throw new NotSupportedException(
                "kompasos.auth_sessions cədvəli canlı sxemdə mövcud deyil. Sessiya müddəti "
                + "(idle + absolute) onsuz tətbiq edilə bilməz; sükutla davam etmək admin "
                + "panelinin heç vaxt bağlanmaması demək olardı (SPEC SEC-011).");
        }
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: mərkəzi hovuz — repozitoriya öz NpgsqlDataSource-unu qurmur.
        return await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
    }
}
