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
/// <see cref="SecretCipher"/> ilə AES-256-GCM şifrələnir və <c>secret_encrypted</c>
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
public sealed class SupabaseTelegramConfigRepository : TenantScopedRepositoryBase, ITelegramConfigRepository
{
    private readonly IConfigManager _config;
    private readonly SecretCipher _cipher;
    private readonly ILogger<SupabaseTelegramConfigRepository> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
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
            @"SELECT tenant_id, token_mask, chat_id, is_active, updated_by, updated_at
              FROM kompasos.telegram_config WHERE tenant_id = @t", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;

        var mask = r.IsDBNull(1) ? string.Empty : r.GetString(1);
        var updatedAt = r.IsDBNull(5) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(5);
        var handle = mask.Length > 0
            ? new SecretHandle(mask, updatedAt ?? DateTimeOffset.MinValue)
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
            await using var archive = new NpgsqlCommand(@"
                INSERT INTO kompasos.telegram_config_history
                    (tenant_id, token_mask, chat_id, is_active, updated_by, archived_at)
                SELECT tenant_id, token_mask, chat_id, is_active, updated_by, now()
                FROM kompasos.telegram_config WHERE tenant_id = @t", session.Connection, tx);
            archive.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
            await archive.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using var upsert = new NpgsqlCommand(@"
            INSERT INTO kompasos.telegram_config
                (tenant_id, token_mask, secret_encrypted, chat_id, is_active, updated_by, updated_at)
            VALUES (@t, @mask, @enc, @chat, @active, @by, @at)
            ON CONFLICT (tenant_id) DO UPDATE SET
                token_mask       = EXCLUDED.token_mask,
                secret_encrypted = EXCLUDED.secret_encrypted,
                chat_id          = EXCLUDED.chat_id,
                is_active        = EXCLUDED.is_active,
                updated_by       = EXCLUDED.updated_by,
                updated_at       = EXCLUDED.updated_at", session.Connection, tx);
        upsert.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        upsert.Parameters.Add("@mask", NpgsqlDbType.Text).Value = intent.TokenMask;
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
        if (_source is not null) return _source;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_source is not null) return _source;
            var cfg = await _config.LoadAsync(ct).ConfigureAwait(false);
            if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn)) return null;
            _source = NpgsqlDataSource.Create(DsnConverter.ToNpgsql(cfg.PostgresDsn!));
            return _source;
        }
        finally { _gate.Release(); }
    }
}
