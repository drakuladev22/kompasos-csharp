using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Notifications;
using KompasOS.Core.Domain.Security;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC CHAT-1 Faza 3 — <c>kompasos.telegram_config</c> + <c>_history</c> real port.
/// <para>
/// <b>Şifrələmə burada tətbiq olunur (SEC-016):</b> use case-dən gələn plain token
/// <see cref="SecretCipher"/> ilə AES-256-GCM şifrələnir və <c>bot_token_encrypted</c>
/// sütununa Base64 kimi yazılır. DB heç vaxt plain token görmür; domain onsuz da
/// yalnız <see cref="SecretHandle"/> daşıyır.
/// </para>
/// <para>
/// <b>_history arxivi:</b> <see cref="SaveReplacementAsync(TenantScope, Guid, TelegramReplacementIntent, Guid, DateTimeOffset, CancellationToken)"/>
/// köhnə sətri INSERT ilə <c>telegram_config_history</c>-yə köçürüb UPDATE (upsert) edir —
/// «kim nə vaxt hansı chat-a yönləndirdi» sualı cavabsız qalmasın.
/// </para>
/// <para>
/// <b>Wave 9 Batch B tenant scope:</b> hər DML-də <c>OpenScopedAsync</c> GUC-ları qurur;
/// scope tenant_id argumenti ilə <see cref="TenantScopedRepositoryBase.AssertTenantMatch"/>
/// vasitəsilə tutuşdurulur (cross-tenant yazma cəhdi fail-closed).
/// </para>
/// </summary>
// Encrypt/Decrypt DPAPI ilə wrap olunmuş master açardan istifadə edir — Windows-only elan
// edirik ki, cross-platform çağırış xəbərdarlığı (CA1416) yaranmasın. Kompas WPF host onsuz
// da win-x64.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class SupabaseTelegramConfigRepository
    : TenantScopedRepositoryBase, ITelegramConfigRepository, Integrations.ITelegramCredentialsSource
{
    // ─────────────────────────────────────────────────────────────────────────────
    // FAZA 6 / C-06 + C-07 — YEDDİ SÜTUN ADI DÜZƏLDİLDİ.
    //
    // Kod `token_mask` və `secret_encrypted` yazırdı; canlı `kompasos.telegram_config`-də
    // (7 sütun) maska sütunu ÜMUMİYYƏTLƏ yoxdur və şifrəli dəyərin adı
    // `bot_token_encrypted`-dir. `telegram_config_history` isə (6 sütun) `token_mask`,
    // `is_active`, `updated_by`, `archived_at` SAXLAMIR — orada `bot_token_encrypted`,
    // `chat_id`, `replaced_by`, `replaced_at` var. Nəticə: Telegram konfiqurasiyası nə
    // oxunurdu, nə yazılırdı (hər sorğu `42703`).
    //
    // MASKA: ciphertext-dən maska törədilə bilməz və saxlanacaq sütun yoxdur. Ona görə
    // «token qurulub» faktı `bot_token_encrypted` sütununun boş OLMAMASI ilə ölçülür və
    // domenə sabit `ConfiguredTokenMask` verilir (SupabaseWebhookRepository ilə eyni naxış).
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>«Token qurulub» halında domenə verilən maska.</summary>
    public const string ConfiguredTokenMask = "••••••";

    /// <summary>Oxu sorğusu — canlı sütun dəsti.</summary>
    public const string SelectSql = @"
        SELECT tenant_id, COALESCE(bot_token_encrypted, '') <> '' AS token_configured,
               chat_id, is_active, updated_by, updated_at
          FROM kompasos.telegram_config WHERE tenant_id = @t";

    /// <summary>
    /// Köhnə sətrin arxivlənməsi. Tarixçə cədvəli yalnız «hansı token hansı chat-a
    /// yönləndirilirdi və kim dəyişdi» sualını daşıyır — <c>is_active</c> sütunu orada
    /// yoxdur, ona görə göndərilmir.
    /// </summary>
    public const string ArchiveSql = @"
        INSERT INTO kompasos.telegram_config_history
            (tenant_id, bot_token_encrypted, chat_id, replaced_by, replaced_at)
        SELECT tenant_id, bot_token_encrypted, chat_id, @by, now()
          FROM kompasos.telegram_config WHERE tenant_id = @t";

    /// <summary>Yazı sorğusu — sirr YALNIZ <c>bot_token_encrypted</c>-dədir.</summary>
    public const string UpsertSql = @"
        INSERT INTO kompasos.telegram_config
            (tenant_id, bot_token_encrypted, chat_id, is_active, updated_by, updated_at)
        VALUES (@t, @enc, @chat, @active, @by, @at)
        ON CONFLICT (tenant_id) DO UPDATE SET
            bot_token_encrypted = EXCLUDED.bot_token_encrypted,
            chat_id             = EXCLUDED.chat_id,
            is_active           = EXCLUDED.is_active,
            updated_by          = EXCLUDED.updated_by,
            updated_at          = EXCLUDED.updated_at";

    private readonly IConfigManager _config;
    private readonly SecretCipher _cipher;
    private readonly ILogger<SupabaseTelegramConfigRepository> _log;
    private bool? _tableExists;

    public SupabaseTelegramConfigRepository(
        IConfigManager config, SecretCipher cipher, ILogger<SupabaseTelegramConfigRepository> log)
    {
        _config = config;
        _cipher = cipher;
        _log = log;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<TelegramConfig?> GetAsync(Guid tenantId, CancellationToken ct = default) =>
        GetAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), tenantId, ct);

    public async Task<TelegramConfig?> GetAsync(TenantScope tenantScope, Guid tenantId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, tenantId, "telegram_config.get");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectSql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;

        var configured = !r.IsDBNull(1) && r.GetBoolean(1);
        var updatedAt = r.IsDBNull(5) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(5);
        var handle = configured
            ? new SecretHandle(ConfiguredTokenMask, updatedAt ?? DateTimeOffset.MinValue)
            : SecretHandle.None;
        var chatId = r.IsDBNull(2) ? string.Empty : r.GetString(2);
        var isActive = !r.IsDBNull(3) && r.GetBoolean(3);
        var updatedBy = r.IsDBNull(4) ? (Guid?)null : r.GetGuid(4);
        return TelegramConfig.Hydrate(tenantId, handle, chatId, isActive, updatedBy, updatedAt);
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task SaveReplacementAsync(
        Guid tenantId, TelegramReplacementIntent intent,
        Guid updatedBy, DateTimeOffset atUtc, CancellationToken ct = default) =>
        SaveReplacementAsync(
            tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId),
            tenantId, intent, updatedBy, atUtc, ct);

    public async Task SaveReplacementAsync(
        TenantScope tenantScope, Guid tenantId, TelegramReplacementIntent intent,
        Guid updatedBy, DateTimeOffset atUtc, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, tenantId, "telegram_config.save_replacement");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — telegram_config yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);

        var encrypted = _cipher.Encrypt(intent.PlainToken);

        // «Köhnə sətri arxivləyib yenisini yaz» — bir transaksiyada. Trigger `updated_at`-i
        // now() ilə əvəzləyəcək (TIME-1); parametr göndərmək yalnız yaddaş üçündür.
        await using var tx = await session.Connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        if (intent.ReplacedExisting)
        {
            await using var archive = new NpgsqlCommand(ArchiveSql, session.Connection, tx);
            archive.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
            archive.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = updatedBy;
            await archive.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using var upsert = new NpgsqlCommand(UpsertSql, session.Connection, tx);
        upsert.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        upsert.Parameters.Add("@enc", NpgsqlDbType.Text).Value = encrypted;
        upsert.Parameters.Add("@chat", NpgsqlDbType.Text).Value = intent.ChatId;
        upsert.Parameters.Add("@active", NpgsqlDbType.Boolean).Value = intent.IsActive;
        upsert.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = updatedBy;
        upsert.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = atUtc;
        await upsert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task SetActiveAsync(
        Guid tenantId, bool isActive, Guid updatedBy, DateTimeOffset atUtc, CancellationToken ct = default) =>
        SetActiveAsync(
            tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId),
            tenantId, isActive, updatedBy, atUtc, ct);

    public async Task SetActiveAsync(
        TenantScope tenantScope, Guid tenantId, bool isActive, Guid updatedBy, DateTimeOffset atUtc, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, tenantId, "telegram_config.set_active");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.telegram_config
               SET is_active = @a, updated_by = @by, updated_at = @at
             WHERE tenant_id = @t", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@a", NpgsqlDbType.Boolean).Value = isActive;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = updatedBy;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = atUtc;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // ─────────────────────────── Y-43: şlüz üçün deşifrə oxusu ───────────────────────────

    /// <summary>
    /// Göndərmə kredensialları — <b>şifrəli sütunu bu sinif deşifrə edir</b>, çünki açar
    /// (<see cref="SecretCipher"/>) yalnız buradadır. <see cref="GetAsync(TenantScope, Guid, CancellationToken)"/>
    /// ilə eyni sətri oxuyur, fərq: domen maska alır, şlüz isə açıq token.
    /// </summary>
    public const string SelectCredentialsSql = @"
        SELECT COALESCE(bot_token_encrypted, ''), COALESCE(chat_id, ''), is_active
          FROM kompasos.telegram_config WHERE tenant_id = @t";

    /// <inheritdoc />
    public async Task<Integrations.TelegramSendCredentials?> GetSendCredentialsAsync(
        TenantScope tenantScope, Guid tenantId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        // Root scope BURADA fail-closed rədd edilir (oxu yollarından fərqli olaraq): kredensial
        // «hansısa tenant-in» sətri ola bilməz — Root cross-tenant oxusu birinci gələn sətri
        // götürüb mesajı BAŞQA şirkətin chat-ına göndərərdi.
        if (tenantScope.IsRoot)
            throw new InvalidOperationException(
                "Telegram kredensialları Root (cross-tenant) scope ilə oxuna bilməz — " +
                "hər şirkətin öz bot-u və chat-ı var.");
        AssertTenantMatch(tenantScope, tenantId, "telegram_config.get_credentials");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            _log.LogWarning("TELEGRAM_CREDENTIALS_NO_DB — Postgres bağlantısı konfiqurasiya olunmayıb.");
            return null;
        }

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SelectCredentialsSql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;

        var encrypted = r.GetString(0);
        var chatId = r.GetString(1);
        var isActive = !r.IsDBNull(2) && r.GetBoolean(2);
        if (encrypted.Length == 0)
            return new Integrations.TelegramSendCredentials(string.Empty, chatId, isActive);

        string token;
        try
        {
            token = _cipher.Decrypt(encrypted);
        }
        catch (Exception ex)
        {
            // Deşifrə uğursuzluğu SÜKUTLA «konfiqurasiya yoxdur»a çevrilməməlidir: səbəb
            // adətən açar rotasiyasıdır və operator token-i YENİDƏN daxil etməlidir.
            // Şifrəli mətn və ya exception mesajı log-a düşmür.
            _log.LogError("TELEGRAM_TOKEN_DECRYPT_FAILED tenant={Tenant} error={ExType} — " +
                          "master açar dəyişib ola bilər, bot token-i yenidən təyin edilməlidir.",
                          tenantId, ex.GetType().Name);
            return new Integrations.TelegramSendCredentials(string.Empty, chatId, isActive);
        }

        return new Integrations.TelegramSendCredentials(token, chatId, isActive);
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'telegram_config')", conn);
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        _tableExists = exists;
        if (!exists)
            throw new NotSupportedException(
                "kompasos.telegram_config cədvəli mövcud deyil — DDL-i tətbiq et (CLAUDE.md §7).");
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
