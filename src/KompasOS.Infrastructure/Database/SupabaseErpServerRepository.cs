using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Domain.Security;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 7 — <c>kompasos.erp_servers</c> + <c>kompasos.erp_server_config_backups</c> real port.
/// <para>
/// <b>Parol şifrələməsi (SEC-016):</b> aqreqatdan yalnız <see cref="SecretHandle"/> gəlir
/// (mask + updated_at). Real şifrəli dəyər burada yenilənmir — plain parolu use case
/// bu porta ötürmür.
/// </para>
/// <para>
/// <b>Wave 9 Batch B tenant scope:</b> hər DML-də <c>OpenScopedAsync</c> ilə GUC qurulur;
/// WHERE tenant_id defense-in-depth. Save-də scope <c>server.TenantId</c> ilə uyğunlaşdırılır.
/// </para>
///
/// <para>
/// <b>FAZA 6 / C-08 + T-14 — ÜÇ SXEM SÜRÜŞMƏSİ DÜZƏLDİLDİ.</b>
/// </para>
/// <list type="number">
/// <item>
/// <b>Parol sütunları.</b> Kod <c>password_mask</c>/<c>password_updated_at</c> yazırdı;
/// canlı <c>kompasos.erp_servers</c>-də (24 sütun) belə sütunlar YOXDUR —
/// <c>password_encrypted</c> (NOT NULL) və <c>connector_config_encrypted</c> var. Yəni ERP
/// server siyahısı da, yazısı da <c>42703</c> ilə düşürdü.
/// </item>
/// <item>
/// <b>Nüsxə cədvəli.</b> <c>erp_server_backups</c> canlıda yoxdur; qarşılıq
/// <c>erp_server_config_backups</c>-dır və FORMASI TAMAMİLƏ FƏRQLİDİR: sütun-sütun kopya
/// deyil, TƏK şifrəli JSON sahəsidir
/// (<c>id, server_id, config_json_encrypted, backed_up_by, backed_up_at, was_verified</c>).
/// Ona görə nüsxə artıq <c>INSERT … SELECT</c> ilə deyil, konfiqurasiyanın JSON snapshot-ını
/// <see cref="SecretCipher"/> (AES-256-GCM) ilə şifrələməklə götürülür; bərpa isə deşifrə
/// edib UPDATE-lə geri yazır.
/// </item>
/// <item>
/// <b>Status enum-u.</b> <c>status</c> sütunu <c>kompasos.erp_server_status</c> tipindədir və
/// YALNIZ üç dəyəri var: <c>ACTIVE</c>, <c>INACTIVE</c>, <c>ERROR</c>. Kod isə <c>DRAFT</c> və
/// <c>DISABLED</c> yazırdı — bunlar enum etiketi olmadığı üçün hər yazı <c>22P02</c> ilə
/// düşərdi. Xəritələmə fail-closed seçilib: domendəki <c>Draft</c> və <c>Disabled</c> hər
/// ikisi <c>INACTIVE</c>-ə düşür, geri oxunuşda <c>INACTIVE</c> → <c>Draft</c> olur, çünki
/// <c>ErpServer.HasVerifiedConfig</c> məhz <c>Status != Draft</c> ilə hesablanır — INACTIVE-i
/// <c>Disabled</c> saysaydıq, heç vaxt test edilməmiş server «konfiqurasiyası yoxlanılıb»
/// görünərdi (fail-open). <c>ERROR</c> → <c>Active</c>: server AÇIQDIR, sadəcə son sinxron
/// uğursuz olub (səbəb <c>last_error</c> sütunundadır), söndürülmüş DEYİL.
/// </item>
/// </list>
/// <para>
/// ⚠️ <b>Açıq boşluq (migration-architect üçün):</b> port müqaviləsi
/// (<see cref="IErpServerRepository"/>) plain parolu daşımır, ona görə <c>password_encrypted</c>
/// YENİ sətirdə boş yazılır və mövcud sətirdə TOXUNULMUR (UPDATE siyahısında yoxdur —
/// əvvəlki şifrəli dəyər qorunur). <c>connector_config_encrypted</c> də bu portdan
/// doldurulmur. Real parolun DB-yə düşməsi üçün Core portuna plain-secret parametri
/// əlavə edilməlidir (<see cref="SupabaseWebhookRepository.SaveAsync(TenantScope, Core.Domain.Webhooks.Webhook, string, CancellationToken)"/>
/// naxışı ilə eyni).
/// </para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class SupabaseErpServerRepository : TenantScopedRepositoryBase, IErpServerRepository
{
    /// <summary>
    /// «Parol qurulub» halında domenə verilən maska. Canlı sxemdə maska sütunu yoxdur və
    /// ciphertext-dən maska törətmək mümkün deyil (siyahı sorğusunda deşifrə qadağandır).
    /// </summary>
    public const string ConfiguredPasswordMask = "••••••";

    private readonly IConfigManager _config;
    private readonly SecretCipher _cipher;
    private readonly ILogger<SupabaseErpServerRepository> _log;

    public SupabaseErpServerRepository(
        IConfigManager config, SecretCipher cipher, ILogger<SupabaseErpServerRepository> log)
    {
        _config = config;
        _cipher = cipher;
        _log = log;
    }

    /// <summary>Oxu sütunları — canlı sxemə kilidlənib (test yoxlayır).</summary>
    public const string SelectColumns = @"
        SELECT id, tenant_id, server_name, connector_type, host, port, infobase, username,
               COALESCE(password_encrypted, '') <> '' AS password_configured, updated_at,
               sync_interval_seconds, status, created_at, created_by
        FROM kompasos.erp_servers";

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<ErpServer>> ListAsync(Guid tenantId, CancellationToken ct = default) =>
        ListAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), ct);

    public async Task<IReadOnlyList<ErpServer>> ListAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<ErpServer>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, "erp_servers", ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE (@t::uuid IS NULL OR tenant_id = @t) ORDER BY created_at", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<ErpServer?> GetAsync(Guid tenantId, Guid serverId, CancellationToken ct = default) =>
        GetAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), serverId, ct);

    public async Task<ErpServer?> GetAsync(TenantScope tenantScope, Guid serverId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, "erp_servers", ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE id = @id AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = serverId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    public Task SaveAsync(ErpServer server, CancellationToken ct = default) =>
        SaveAsync(server.TenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(server.TenantId), server, ct);

    public async Task SaveAsync(TenantScope tenantScope, ErpServer server, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, server.TenantId, "erp_server.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        var conn = session.Connection;
        await EnsureTableAsync(conn, "erp_servers", ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(UpsertSql, conn);
        BindUpsertParameters(cmd, server);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Hər iki upsert variantının ORTAQ parametrləri. Tək yerdə saxlanılır ki, yeni sütun
    /// əlavə ediləndə bir variantda unudulmasın (parollu yol yalnız `@password` əlavə edir).
    /// </summary>
    private static void BindUpsertParameters(NpgsqlCommand cmd, ErpServer server)
    {
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = server.Id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = server.TenantId;
        cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = server.ServerName;
        cmd.Parameters.Add("@type", NpgsqlDbType.Text).Value = ConnectorToDb(server.ConnectorType);
        cmd.Parameters.Add("@host", NpgsqlDbType.Text).Value = server.Host;
        cmd.Parameters.Add("@port", NpgsqlDbType.Integer).Value = server.Port;
        cmd.Parameters.Add("@info", NpgsqlDbType.Text).Value = server.Infobase;
        cmd.Parameters.Add("@user", NpgsqlDbType.Text).Value = server.Username;
        cmd.Parameters.Add("@interval", NpgsqlDbType.Integer).Value = server.SyncIntervalSeconds;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(server.Status);
        cmd.Parameters.Add("@created", NpgsqlDbType.TimestampTz).Value = server.CreatedAtUtc;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = server.CreatedBy;
    }

    /// <summary>
    /// Yazı sorğusu — PAROLSUZ variant (Y-45-dən əvvəlki davranış).
    /// <c>password_encrypted</c> NOT NULL olduğu üçün YENİ sətirdə boş sətirlə doldurulur,
    /// DO UPDATE siyahısına isə QƏSDƏN salınmır: mövcud şifrəli parol üzərinə boş dəyər
    /// yazılsaydı, adi bir «adı dəyiş» əməliyyatı serverin parolunu SİLƏRDİ.
    /// <c>status</c> mətn kimi göndərilir və Postgres onu <c>kompasos.erp_server_status</c>
    /// enum-una cast edir — dəyər <see cref="StatusToDb"/>-dan gəlir, yəni həmişə etibarlı
    /// etiketdir.
    /// </summary>
    public const string UpsertSql = @"
        INSERT INTO kompasos.erp_servers
            (id, tenant_id, server_name, connector_type, host, port, infobase, username,
             password_encrypted, sync_interval_seconds, status, created_at, created_by)
        VALUES
            (@id, @t, @name, @type, @host, @port, @info, @user,
             '', @interval, @status, @created, @by)
        ON CONFLICT (id) DO UPDATE SET
            server_name           = EXCLUDED.server_name,
            connector_type        = EXCLUDED.connector_type,
            host                  = EXCLUDED.host,
            port                  = EXCLUDED.port,
            infobase              = EXCLUDED.infobase,
            username              = EXCLUDED.username,
            sync_interval_seconds = EXCLUDED.sync_interval_seconds,
            status                = EXCLUDED.status,
            updated_at            = now()";

    /// <summary>
    /// FAZA 6 / Y-45 — PAROLLU yazı. Fərq yalnız <c>password_encrypted</c>-dədir: o, həm
    /// INSERT-də, həm <c>DO UPDATE</c>-də yazılır.
    /// <para>
    /// Ayrı SQL sabiti saxlanılır (şərti parametr yerinə), çünki <c>DO UPDATE</c> siyahısı
    /// SQL mətninin özündədir — dinamik qurmaq sorğunun plan keşini pozar və mətnin
    /// testlə kilidlənməsini çətinləşdirərdi.
    /// </para>
    /// </summary>
    public const string UpsertWithPasswordSql = @"
        INSERT INTO kompasos.erp_servers
            (id, tenant_id, server_name, connector_type, host, port, infobase, username,
             password_encrypted, sync_interval_seconds, status, created_at, created_by)
        VALUES
            (@id, @t, @name, @type, @host, @port, @info, @user,
             @password, @interval, @status, @created, @by)
        ON CONFLICT (id) DO UPDATE SET
            server_name           = EXCLUDED.server_name,
            connector_type        = EXCLUDED.connector_type,
            host                  = EXCLUDED.host,
            port                  = EXCLUDED.port,
            infobase              = EXCLUDED.infobase,
            username              = EXCLUDED.username,
            password_encrypted    = EXCLUDED.password_encrypted,
            sync_interval_seconds = EXCLUDED.sync_interval_seconds,
            status                = EXCLUDED.status,
            updated_at            = now()";

    /// <inheritdoc />
    public async Task SaveAsync(
        TenantScope tenantScope, ErpServer server, string? plainPassword, CancellationToken ct = default)
    {
        // Parol verilmiyibsə köhnə (parola toxunmayan) yola düşürük — «adı dəyiş»
        // əməliyyatı parolu silməməlidir.
        if (plainPassword is null)
        {
            await SaveAsync(tenantScope, server, ct).ConfigureAwait(false);
            return;
        }

        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, server.TenantId, "erp_server.save_with_password");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");

        // AES-256-GCM. Açıq parol NƏ log-a, NƏ aqreqata, NƏ də istisna mətninə düşür.
        var encrypted = _cipher.Encrypt(plainPassword);

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(UpsertWithPasswordSql, session.Connection);
        BindUpsertParameters(cmd, server);
        cmd.Parameters.Add("@password", NpgsqlDbType.Text).Value = encrypted;

        var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (affected == 0)
            throw new InvalidOperationException(
                $"ERP server yazılmadı (id={server.Id}) — RLS scope uyğunsuzluğu ehtimalı.");

        _log.LogInformation("ERP_SERVER_PASSWORD_SAVED server={Server}", server.Id);
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task BackupAsync(Guid tenantId, Guid serverId, CancellationToken ct = default) =>
        BackupAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), serverId, ct);

    public async Task BackupAsync(TenantScope tenantScope, Guid serverId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        // Sükutlu `return` = çağıran «nüsxə götürüldü» sanır və serveri dəyişir/silir;
        // geri qaytarılacaq nüsxə isə mövcud deyil. Fail-closed: açıq istisna.
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — ERP server nüsxəsi götürülə bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        var conn = session.Connection;
        await EnsureTableAsync(conn, "erp_server_config_backups", ct).ConfigureAwait(false);

        // Canlı nüsxə cədvəli sütun-sütun kopya SAXLAMIR — tək `config_json_encrypted`
        // sahəsi var. Ona görə əvvəlcə hazırkı sətir oxunur, JSON-a çevrilir, şifrələnir.
        var current = await GetAsync(tenantScope, serverId, ct).ConfigureAwait(false);
        if (current is null)
            throw new InvalidOperationException(
                $"ERP server tapılmadı (id={serverId}) — nüsxə götürülə bilmədi.");

        await using var cmd = new NpgsqlCommand(InsertBackupSql, conn);
        cmd.Parameters.Add("@server", NpgsqlDbType.Uuid).Value = serverId;
        cmd.Parameters.Add("@cfg", NpgsqlDbType.Text).Value = _cipher.Encrypt(SerializeConfig(current));
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = current.CreatedBy;
        // `was_verified` — nüsxənin götürüldüyü anda konfiqurasiya test edilmişdimi.
        // Domendə eyni sual `HasVerifiedConfig` ilə cavablanır (Status != Draft).
        cmd.Parameters.Add("@verified", NpgsqlDbType.Boolean).Value = current.HasVerifiedConfig;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Nüsxə yazısı — canlı <c>erp_server_config_backups</c> sütunları.</summary>
    public const string InsertBackupSql = @"
        INSERT INTO kompasos.erp_server_config_backups
            (server_id, config_json_encrypted, backed_up_by, was_verified)
        VALUES (@server, @cfg, @by, @verified)";

    /// <summary>Son nüsxənin seçilməsi — LIFO (<c>backed_up_at DESC</c>).</summary>
    public const string SelectLastBackupSql = @"
        SELECT b.id, b.config_json_encrypted
          FROM kompasos.erp_server_config_backups b
          JOIN kompasos.erp_servers s ON s.id = b.server_id
         WHERE b.server_id = @id AND (@t::uuid IS NULL OR s.tenant_id = @t)
         ORDER BY b.backed_up_at DESC
         LIMIT 1";

    /// <summary>Bərpa olunmuş konfiqurasiyanın ana cədvələ yazılması.</summary>
    public const string RestoreUpdateSql = @"
        UPDATE kompasos.erp_servers SET
            server_name           = @name,
            connector_type        = @type,
            host                  = @host,
            port                  = @port,
            infobase              = @info,
            username              = @user,
            sync_interval_seconds = @interval,
            status                = @status,
            updated_at            = now()
        WHERE id = @id AND (@t::uuid IS NULL OR tenant_id = @t)";

    /// <summary>Nüsxə sətrinin silinməsi — LIFO invariantı (eyni sətir təkrar bərpa olunmasın).</summary>
    public const string DeleteBackupSql =
        "DELETE FROM kompasos.erp_server_config_backups WHERE id = @b";

    /// <summary>
    /// Nüsxə JSON-u. Sirr DAŞIMIR — yalnız konfiqurasiya sahələri. Şəkil sabitdir, çünki
    /// bərpa yolu eyni açarları oxuyur; sahə adı dəyişsə <see cref="DeserializeConfig"/>
    /// UCADAN düşür (sükutla defolt dəyər QOYMUR).
    /// </summary>
    internal static string SerializeConfig(ErpServer s) =>
        System.Text.Json.JsonSerializer.Serialize(new ErpConfigSnapshot(
            s.TenantId, s.ServerName, ConnectorToDb(s.ConnectorType), s.Host, s.Port,
            s.Infobase, s.Username, s.SyncIntervalSeconds, StatusToDb(s.Status),
            s.CreatedAtUtc, s.CreatedBy));

    internal static ErpConfigSnapshot DeserializeConfig(string json) =>
        System.Text.Json.JsonSerializer.Deserialize<ErpConfigSnapshot>(json)
        ?? throw new InvalidOperationException(
            "ERP nüsxə JSON-u oxuna bilmədi — konfiqurasiya bərpa edilə bilməz.");

    /// <summary>Şifrələnmiş nüsxənin daxili şəkli (yalnız bu sinif üçün).</summary>
    internal sealed record ErpConfigSnapshot(
        Guid TenantId, string ServerName, string ConnectorType, string Host, int Port,
        string Infobase, string Username, int SyncIntervalSeconds, string Status,
        DateTimeOffset CreatedAtUtc, Guid CreatedBy);

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<ErpServer?> RestoreLastBackupAsync(
        Guid tenantId, Guid serverId, Guid actorId, DateTimeOffset atUtc, CancellationToken ct = default) =>
        RestoreLastBackupAsync(
            tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId),
            serverId, actorId, atUtc, ct);

    public async Task<ErpServer?> RestoreLastBackupAsync(
        TenantScope tenantScope, Guid serverId, Guid actorId, DateTimeOffset atUtc, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        var conn = session.Connection;
        await EnsureTableAsync(conn, "erp_server_config_backups", ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        Guid backupId;
        ErpConfigSnapshot snapshot;

        await using (var pick = new NpgsqlCommand(SelectLastBackupSql, conn, tx))
        {
            pick.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            pick.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = serverId;
            await using var r = await pick.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
            backupId = r.GetGuid(0);
            snapshot = DeserializeConfig(_cipher.Decrypt(r.GetString(1)));
        }

        // Parol sütunu bərpada TOXUNULMUR — nüsxə sirr daşımır, ona görə onu «bərpa etmək»
        // əslində SİLMƏK olardı. Mövcud `password_encrypted` olduğu kimi qalır.
        var restored = ErpServer.Hydrate(
            id: serverId,
            tenantId: snapshot.TenantId,
            serverName: snapshot.ServerName,
            type: ConnectorFromDb(snapshot.ConnectorType),
            host: snapshot.Host,
            port: snapshot.Port,
            infobase: snapshot.Infobase,
            username: snapshot.Username,
            password: SecretHandle.None,
            syncIntervalSeconds: snapshot.SyncIntervalSeconds,
            status: StatusFromDb(snapshot.Status),
            createdAtUtc: snapshot.CreatedAtUtc,
            createdBy: snapshot.CreatedBy);

        // Ana cədvələ yaz + backup sətrini sil (LIFO invariantı: eyni sətir təkrar bərpaya cəlb olunmasın).
        await using (var upsert = new NpgsqlCommand(RestoreUpdateSql, conn, tx))
        {
            upsert.Parameters.Add("@name", NpgsqlDbType.Text).Value = restored.ServerName;
            upsert.Parameters.Add("@type", NpgsqlDbType.Text).Value = ConnectorToDb(restored.ConnectorType);
            upsert.Parameters.Add("@host", NpgsqlDbType.Text).Value = restored.Host;
            upsert.Parameters.Add("@port", NpgsqlDbType.Integer).Value = restored.Port;
            upsert.Parameters.Add("@info", NpgsqlDbType.Text).Value = restored.Infobase;
            upsert.Parameters.Add("@user", NpgsqlDbType.Text).Value = restored.Username;
            upsert.Parameters.Add("@interval", NpgsqlDbType.Integer).Value = restored.SyncIntervalSeconds;
            upsert.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(restored.Status);
            upsert.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            upsert.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = serverId;
            await upsert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var del = new NpgsqlCommand(DeleteBackupSql, conn, tx))
        {
            del.Parameters.Add("@b", NpgsqlDbType.Uuid).Value = backupId;
            await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return restored;
    }

    // Ordinal sıra `SelectColumns` ilə bağlıdır:
    // 0 id · 1 tenant_id · 2 server_name · 3 connector_type · 4 host · 5 port · 6 infobase ·
    // 7 username · 8 password_configured (hesablanır) · 9 updated_at ·
    // 10 sync_interval_seconds · 11 status · 12 created_at · 13 created_by
    private static ErpServer Read(NpgsqlDataReader r)
    {
        var configured = !r.IsDBNull(8) && r.GetBoolean(8);
        var updatedAt = r.IsDBNull(9) ? DateTimeOffset.MinValue : r.GetFieldValue<DateTimeOffset>(9);
        var handle = configured ? new SecretHandle(ConfiguredPasswordMask, updatedAt) : SecretHandle.None;
        return ErpServer.Hydrate(
            id: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            serverName: r.GetString(2),
            type: ConnectorFromDb(r.GetString(3)),
            host: r.GetString(4),
            port: r.GetInt32(5),
            infobase: r.GetString(6),
            username: r.GetString(7),
            password: handle,
            syncIntervalSeconds: r.GetInt32(10),
            status: StatusFromDb(r.GetString(11)),
            createdAtUtc: r.GetFieldValue<DateTimeOffset>(12),
            createdBy: r.GetGuid(13));
    }

    private static string ConnectorToDb(ErpConnectorType t) => t switch
    {
        ErpConnectorType.Http => "HTTP",
        ErpConnectorType.Com => "COM",
        ErpConnectorType.FileExchange => "FILE_EXCHANGE",
        _ => throw new ArgumentOutOfRangeException(nameof(t), t, "Naməlum connector tipi."),
    };

    private static ErpConnectorType ConnectorFromDb(string s) => s switch
    {
        "HTTP" => ErpConnectorType.Http,
        "COM" => ErpConnectorType.Com,
        "FILE_EXCHANGE" => ErpConnectorType.FileExchange,
        _ => throw new NotSupportedException($"Naməlum connector tipi DB-dən gəldi: {s}"),
    };

    /// <summary>
    /// Domen statusu → canlı <c>kompasos.erp_server_status</c> enum etiketi.
    /// Enum-un YALNIZ üç dəyəri var: <c>ACTIVE</c>, <c>INACTIVE</c>, <c>ERROR</c>
    /// (<c>DRAFT</c>/<c>DISABLED</c> etiket DEYİL — köhnə kod onları yazdığı üçün hər
    /// yazı <c>22P02</c> ilə düşürdü). <c>ERROR</c> BU YOLDAN yazılmır: o, sinxron
    /// nəticəsini əks etdirən runtime vəziyyətidir, konfiqurasiya qərarı deyil.
    /// </summary>
    public static string StatusToDb(ErpServerStatus s) => s switch
    {
        ErpServerStatus.Draft => "INACTIVE",
        ErpServerStatus.Active => "ACTIVE",
        ErpServerStatus.Disabled => "INACTIVE",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum ERP statusu."),
    };

    /// <summary>
    /// Canlı enum etiketi → domen statusu. Fail-closed seçim: <c>INACTIVE</c> →
    /// <see cref="ErpServerStatus.Draft"/>, çünki <c>ErpServer.HasVerifiedConfig</c>
    /// <c>Status != Draft</c>-dır — <c>Disabled</c> qaytarsaydıq heç vaxt test edilməmiş
    /// server «konfiqurasiyası yoxlanılıb» sayılardı. <c>ERROR</c> →
    /// <see cref="ErpServerStatus.Active"/>: server açıqdır, sadəcə son sinxron uğursuzdur
    /// (səbəb <c>last_error</c> sütunundadır).
    /// </summary>
    public static ErpServerStatus StatusFromDb(string s) => s?.ToUpperInvariant() switch
    {
        "ACTIVE" => ErpServerStatus.Active,
        "INACTIVE" => ErpServerStatus.Draft,
        "ERROR" => ErpServerStatus.Active,
        _ => throw new NotSupportedException($"Naməlum ERP statusu DB-dən gəldi: {s}"),
    };

    // Keş CƏDVƏL BAŞINA-dır. Əvvəl tək `bool?` idi: `erp_servers` yoxlandıqdan sonra
    // `erp_server_config_backups` HEÇ VAXT yoxlanmırdı — yəni ikinci cədvəlin yoxluğu
    // yalnız runtime `42P01` kimi üzə çıxardı, üstəlik başqa yerdə.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _checkedTables = new(StringComparer.Ordinal);

    private async Task EnsureTableAsync(NpgsqlConnection conn, string tableName, CancellationToken ct)
    {
        if (_checkedTables.ContainsKey(tableName)) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = @tn)", conn);
        cmd.Parameters.Add("@tn", NpgsqlDbType.Text).Value = tableName;
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (!exists)
            throw new NotSupportedException(
                $"kompasos.{tableName} cədvəli mövcud deyil — DDL-i tətbiq et (CLAUDE.md §7).");
        _checkedTables[tableName] = true;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }
}
