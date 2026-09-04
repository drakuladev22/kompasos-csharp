using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Storage;

/// <summary>
/// Python `storage/connections.py::DriveConnectionRepository` portu —
/// <c>kompasos.drive_connections</c> reyestri.
///
/// <para>
/// <b>Niyə hər sorğuda AÇIQ <c>tenant_id</c> filtri var — RLS var-kən:</b> repo şərti RLS-Ə
/// ƏLAVƏ ikinci qatdır. Python versiyası əvvəl yalnız RLS-ə söykənirdi; inteqrasiya testləri
/// BYPASSRLS rolla (postgres) işlədikdə izolyasiya YOX OLURDU və başqa tenant-ın bağlantısı
/// görünürdü. İstehsalatda rol <c>kompasos_app</c> olduğundan RLS onsuz da qoruyur — açıq filtr
/// onu DUBLİR edir ki, səlahiyyətli rol altında belə çarpaz-tenant oxuma strukturca mümkün
/// olmasın.
/// </para>
///
/// <para>
/// <b>Şifrələmə:</b> <c>oauth_refresh_token</c> sütununa YALNIZ <see cref="SecretCipher"/> ilə
/// AES-256-GCM şifrələnmiş Base64 yazılır — DB heç vaxt plain refresh token görmür (SEC-016).
/// </para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class SupabaseDriveConnectionRepository : TenantScopedRepositoryBase, IDriveConnectionRepository
{
    // Token SÜTUNU burada QƏSDƏN yoxdur — o, yalnız `GetRefreshTokenAsync()` ilə, açıq şəkildə
    // istənildikdə oxunur. Beləliklə siyahı sorğusu təsadüfən sirri yaddaşa gətirmir.
    private const string SelectColumns = @"
        SELECT id, tenant_id, google_account_email, status::text, root_folder_id,
               quota_used_bytes, quota_total_bytes, quota_checked_at,
               quota_warning_sent_at, connected_at, archived_at, last_error, last_error_at
          FROM kompasos.drive_connections
         WHERE tenant_id = @t";

    private readonly IConfigManager _config;
    private readonly SecretCipher _cipher;
    private readonly ILogger<SupabaseDriveConnectionRepository> _log;

    public SupabaseDriveConnectionRepository(
        IConfigManager config, SecretCipher cipher, ILogger<SupabaseDriveConnectionRepository> log)
    {
        _config = config;
        _cipher = cipher;
        _log = log;
    }

    public async Task<IReadOnlyList<DriveConnection>> ListAllAsync(
        TenantScope scope, Guid tenantId, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        AssertTenantMatch(scope, tenantId, "drive_connections.list_all");

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SelectColumns + " ORDER BY connected_at DESC", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;

        var list = new List<DriveConnection>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Map(r));
        return list;
    }

    public async Task<DriveConnection?> GetAsync(
        TenantScope scope, Guid tenantId, Guid connectionId, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        AssertTenantMatch(scope, tenantId, "drive_connections.get");

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SelectColumns + " AND id = @id", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = connectionId;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Map(r) : null;
    }

    public async Task<DriveConnection?> GetActiveAsync(TenantScope scope, Guid tenantId, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        AssertTenantMatch(scope, tenantId, "drive_connections.get_active");

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " AND status = 'ACTIVE'::kompasos.drive_connection_status", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Map(r) : null;
    }

    public async Task<DriveConnection> RequireActiveAsync(TenantScope scope, Guid tenantId, CancellationToken ct = default)
    {
        var connection = await GetActiveAsync(scope, tenantId, ct).ConfigureAwait(false);
        return connection ?? throw new NoActiveDriveConnectionException(
            new Dictionary<string, string> { ["tenant_id"] = tenantId.ToString() });
    }

    /// <summary>
    /// Yeni hesabı qoşur və AKTİV edir; köhnəsi arxivlənir.
    /// <para>
    /// Hər ikisi EYNİ tranzaksiyadadır: <c>uq_drive_one_active_per_tenant</c> qismən unikal
    /// indeksi iki aktiv sətrin bir an belə mövcud olmasına imkan vermir, ona görə arxivləmə
    /// yazılışdan ƏVVƏL olmalıdır.
    /// </para>
    /// </summary>
    public async Task<DriveConnection> ConnectAsync(
        TenantScope scope, Guid tenantId, string googleAccountEmail, string refreshToken,
        Guid? connectedBy, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        AssertTenantMatch(scope, tenantId, "drive_connections.connect");
        if (string.IsNullOrWhiteSpace(refreshToken))
            throw new ArgumentException("Refresh token boş ola bilməz.", nameof(refreshToken));

        var newId = Guid.NewGuid();
        var encrypted = _cipher.Encrypt(refreshToken);

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var tx = await session.Connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        int archived;
        await using (var archiveCmd = new NpgsqlCommand(@"
            UPDATE kompasos.drive_connections
               SET status = 'ARCHIVED'::kompasos.drive_connection_status, archived_at = @at
             WHERE tenant_id = @t
               AND status IN ('ACTIVE'::kompasos.drive_connection_status,
                              'QUOTA_EXCEEDED'::kompasos.drive_connection_status,
                              'REVOKED'::kompasos.drive_connection_status)", session.Connection, tx))
        {
            archiveCmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
            archiveCmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = nowUtc;
            archived = await archiveCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var insert = new NpgsqlCommand(@"
            INSERT INTO kompasos.drive_connections
                (id, tenant_id, google_account_email, oauth_refresh_token, status, connected_by, connected_at)
            VALUES (@id, @t, @email, @token, 'ACTIVE'::kompasos.drive_connection_status, @by, @at)", session.Connection, tx))
        {
            insert.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = newId;
            insert.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
            insert.Parameters.Add("@email", NpgsqlDbType.Text).Value = googleAccountEmail;
            insert.Parameters.Add("@token", NpgsqlDbType.Text).Value = encrypted;
            insert.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = (object?)connectedBy ?? DBNull.Value;
            insert.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = nowUtc;
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);

        _log.LogWarning(
            "DRIVE_CONNECTION_SWITCHED tenant={Tenant} new_connection_id={NewId} archived_count={Archived} " +
            "account={Account} impact=yeni-şəkillər-yeni-hesaba-gedir-köhnələr-yerində-qalır",
            tenantId, newId, archived, googleAccountEmail);

        return await GetAsync(scope, tenantId, newId, ct).ConfigureAwait(false)
               ?? throw new StorageException("Yeni bağlantı yazıldı, lakin oxuna bilmədi");
    }

    public async Task<string> GetRefreshTokenAsync(
        TenantScope scope, Guid tenantId, Guid connectionId, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        AssertTenantMatch(scope, tenantId, "drive_connections.refresh_token");

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "SELECT oauth_refresh_token FROM kompasos.drive_connections WHERE id = @id AND tenant_id = @t",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = connectionId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;

        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (value is not string encrypted || encrypted.Length == 0)
            throw new StorageException(
                "Drive bağlantısı tapılmadı",
                context: new Dictionary<string, string> { ["connection_id"] = connectionId.ToString() });

        // Token DƏYƏRİ yox, yalnız çağırış FAKTİ jurnala düşür.
        _log.LogInformation("DRIVE_TOKEN_ACCESSED connection_id={ConnectionId}", connectionId);
        return _cipher.Decrypt(encrypted);
    }

    public async Task UpdateQuotaAsync(
        TenantScope scope, Guid tenantId, Guid connectionId, QuotaStatus quota,
        DateTimeOffset nowUtc, bool markExceeded, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        AssertTenantMatch(scope, tenantId, "drive_connections.update_quota");

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.drive_connections
               SET quota_used_bytes = @used,
                   quota_total_bytes = @total,
                   quota_checked_at = @at,
                   status = CASE
                       WHEN @exceeded AND status = 'ACTIVE'::kompasos.drive_connection_status
                            THEN 'QUOTA_EXCEEDED'::kompasos.drive_connection_status
                       ELSE status
                   END
             WHERE id = @id AND tenant_id = @t", session.Connection);
        cmd.Parameters.Add("@used", NpgsqlDbType.Bigint).Value = quota.UsedBytes;
        cmd.Parameters.Add("@total", NpgsqlDbType.Bigint).Value = (object?)quota.TotalBytes ?? DBNull.Value;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = nowUtc;
        cmd.Parameters.Add("@exceeded", NpgsqlDbType.Boolean).Value = markExceeded;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = connectionId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// YALNIZ <c>ACTIVE</c>/<c>QUOTA_EXCEEDED</c> sətrə toxunur: <c>ARCHIVED</c> bağlantının
    /// token-i onsuz da işlədilmir və onu REVOKED-a keçirsək, KÖHNƏ şəkillərin oxunmasının niyə
    /// dayandığı sualı ortaya çıxardı.
    /// </summary>
    public async Task<bool> MarkRevokedAsync(
        TenantScope scope, Guid tenantId, Guid connectionId, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        AssertTenantMatch(scope, tenantId, "drive_connections.mark_revoked");

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.drive_connections
               SET status = 'REVOKED'::kompasos.drive_connection_status,
                   last_error = @err,
                   last_error_at = @at
             WHERE id = @id AND tenant_id = @t
               AND status IN ('ACTIVE'::kompasos.drive_connection_status,
                              'QUOTA_EXCEEDED'::kompasos.drive_connection_status)", session.Connection);
        cmd.Parameters.Add("@err", NpgsqlDbType.Text).Value = "Google razılığı geri alınıb (invalid_grant)";
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = nowUtc;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = connectionId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;

        var changed = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (changed > 0)
            _log.LogWarning(
                "DRIVE_CONSENT_REVOKED tenant={Tenant} connection_id={ConnectionId} " +
                "impact=yeni-şəkillər-lokal-növbədə-gözləyir-hesab-yenidən-qoşulmalıdır",
                tenantId, connectionId);
        return changed > 0;
    }

    public async Task MarkQuotaWarningSentAsync(
        TenantScope scope, Guid tenantId, Guid connectionId, DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        AssertTenantMatch(scope, tenantId, "drive_connections.mark_quota_warning");

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "UPDATE kompasos.drive_connections SET quota_warning_sent_at = @at WHERE id = @id AND tenant_id = @t",
            session.Connection);
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = nowUtc;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = connectionId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task SetRootFolderAsync(
        TenantScope scope, Guid tenantId, Guid connectionId, string folderId, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        AssertTenantMatch(scope, tenantId, "drive_connections.set_root_folder");

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "UPDATE kompasos.drive_connections SET root_folder_id = @f WHERE id = @id AND tenant_id = @t",
            session.Connection);
        cmd.Parameters.Add("@f", NpgsqlDbType.Text).Value = folderId;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = connectionId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task RecordErrorAsync(
        TenantScope scope, Guid tenantId, Guid connectionId, string message, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        AssertTenantMatch(scope, tenantId, "drive_connections.record_error");

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "UPDATE kompasos.drive_connections SET last_error = @err, last_error_at = now() WHERE id = @id AND tenant_id = @t",
            session.Connection);
        cmd.Parameters.Add("@err", NpgsqlDbType.Text).Value = message.Length > 500 ? message[..500] : message;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = connectionId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static DriveConnection Map(NpgsqlDataReader r) => new(
        Id: r.GetGuid(0),
        TenantId: r.GetGuid(1),
        GoogleAccountEmail: r.GetString(2),
        Status: ParseStatus(r.GetString(3)),
        RootFolderId: r.IsDBNull(4) ? null : r.GetString(4),
        QuotaUsedBytes: r.IsDBNull(5) ? null : r.GetInt64(5),
        QuotaTotalBytes: r.IsDBNull(6) ? null : r.GetInt64(6),
        QuotaCheckedAtUtc: r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7),
        QuotaWarningSentAtUtc: r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8),
        ConnectedAtUtc: r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9),
        ArchivedAtUtc: r.IsDBNull(10) ? null : r.GetFieldValue<DateTimeOffset>(10),
        LastError: r.IsDBNull(11) ? null : r.GetString(11),
        LastErrorAtUtc: r.IsDBNull(12) ? null : r.GetFieldValue<DateTimeOffset>(12));

    /// <summary>
    /// DB enum mətnini C# enum-una çevirir. <b>Naməlum dəyər sükutla ACTIVE olmur</b> —
    /// gələcəkdə əlavə olunan status-u «yükləməyə hazır» saymaq sübutu səhv hesaba göndərərdi.
    /// </summary>
    private static DriveConnectionStatus ParseStatus(string raw) => raw switch
    {
        "ACTIVE" => DriveConnectionStatus.Active,
        "ARCHIVED" => DriveConnectionStatus.Archived,
        "QUOTA_EXCEEDED" => DriveConnectionStatus.QuotaExceeded,
        "REVOKED" => DriveConnectionStatus.Revoked,
        _ => throw new StorageException(
            $"Naməlum drive_connection_status: {raw}",
            context: new Dictionary<string, string> { ["status"] = raw }),
    };

    private async Task<NpgsqlDataSource> RequireSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
                throw new InvalidOperationException(
                    "Postgres bağlantısı konfiqurasiya olunmayıb — drive_connections oxuna bilmədi.");
        return src;
    }
}

/// <summary><c>kompasos.drive_folder_cache</c> üzərində paylaşılan qovluq keşi.</summary>
public sealed class PostgresDriveFolderCache : IDriveFolderCache
{
    private readonly IConfigManager _config;
    private readonly TenantScope _scope;
    private readonly Guid _tenantId;

    public PostgresDriveFolderCache(IConfigManager config, TenantScope scope, Guid tenantId)
    {
        _config = config;
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        _tenantId = tenantId;
    }

    public async Task<string?> GetAsync(Guid connectionId, Guid storeId, string yearMonth, CancellationToken ct = default)
    {
        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(_scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT drive_folder_id FROM kompasos.drive_folder_cache
             WHERE drive_connection_id = @c AND store_id = @s AND year_month = @ym AND tenant_id = @t",
            session.Connection);
        cmd.Parameters.Add("@c", NpgsqlDbType.Uuid).Value = connectionId;
        cmd.Parameters.Add("@s", NpgsqlDbType.Uuid).Value = storeId;
        cmd.Parameters.Add("@ym", NpgsqlDbType.Text).Value = yearMonth;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = _tenantId;
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    public async Task PutAsync(Guid connectionId, Guid storeId, string yearMonth, string folderId, CancellationToken ct = default)
    {
        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(_scope, ct).ConfigureAwait(false);
        // `DO NOTHING`: iki PC eyni anda qovluq yaratmağa cəhd edə bilər — birincinin yazdığı
        // ID qalır, ikincininki sükutla atılır. Drive tərəfdə yetim qovluq qala bilər, lakin
        // sübut həmişə keşdəki (yəni bütün PC-lərin razılaşdığı) qovluğa gedir.
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.drive_folder_cache
                (tenant_id, drive_connection_id, store_id, year_month, drive_folder_id)
            VALUES (@t, @c, @s, @ym, @f)
            ON CONFLICT (drive_connection_id, store_id, year_month) DO NOTHING", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = _tenantId;
        cmd.Parameters.Add("@c", NpgsqlDbType.Uuid).Value = connectionId;
        cmd.Parameters.Add("@s", NpgsqlDbType.Uuid).Value = storeId;
        cmd.Parameters.Add("@ym", NpgsqlDbType.Text).Value = yearMonth;
        cmd.Parameters.Add("@f", NpgsqlDbType.Text).Value = folderId;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<NpgsqlDataSource> RequireSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
                throw new InvalidOperationException(
                    "Postgres bağlantısı konfiqurasiya olunmayıb — drive_folder_cache oxuna bilmədi.");
        return src;
    }
}
