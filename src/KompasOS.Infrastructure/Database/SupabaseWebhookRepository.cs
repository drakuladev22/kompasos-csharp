using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Security;
using KompasOS.Core.Domain.Webhooks;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC v2 Faza 12.2 — <c>kompasos.webhook_endpoints</c> real port.
/// <para>
/// <b>Secret şifrələnib yazılır (SEC-016):</b> aqreqat plain-i heç vaxt daşımır; use case
/// <see cref="SaveAsync(TenantScope, Webhook, string, CancellationToken)"/>-ə plain açarı bir dəfə verir,
/// <see cref="SecretCipher"/> AES-256-GCM ilə şifrələyib <c>secret_encrypted</c>-ə yazır.
/// </para>
/// <para>
/// <b>URL yoxlaması BURADA TƏKRARLANMIR:</b> aqreqat onsuz da yazı anında yoxlayır (SSRF qapısı).
/// DB tərəfində CHECK CONSTRAINT «hər qayda iki yerdə» qaydası (CLAUDE.md §5) ilə saxlanılır.
/// </para>
/// <para>
/// <b>Wave 9 Batch B tenant scope:</b> hər DML-də <c>OpenScopedAsync</c> GUC-ları qurur;
/// scope Save-də <c>webhook.TenantId</c> ilə tutuşdurulur.
/// </para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class SupabaseWebhookRepository : TenantScopedRepositoryBase, IWebhookRepository
{
    private readonly IConfigManager _config;
    private readonly SecretCipher _cipher;
    private readonly ILogger<SupabaseWebhookRepository> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tableExists;

    public SupabaseWebhookRepository(
        IConfigManager config, SecretCipher cipher, ILogger<SupabaseWebhookRepository> log)
    {
        _config = config;
        _cipher = cipher;
        _log = log;
    }

    private const string SelectColumns = @"
        SELECT id, tenant_id, event_type, target_url, secret_mask, secret_updated_at,
               is_active, created_by, created_at
        FROM kompasos.webhook_endpoints";

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<Webhook>> ListAsync(Guid tenantId, CancellationToken ct = default) =>
        ListAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), ct);

    public async Task<IReadOnlyList<Webhook>> ListAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<Webhook>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE (@t::uuid IS NULL OR tenant_id = @t) ORDER BY created_at", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<Webhook?> GetAsync(Guid tenantId, Guid webhookId, CancellationToken ct = default) =>
        GetAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), webhookId, ct);

    public async Task<Webhook?> GetAsync(TenantScope tenantScope, Guid webhookId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE id = @id AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = webhookId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    public Task SaveAsync(Webhook webhook, string plainSecret, CancellationToken ct = default) =>
        SaveAsync(
            webhook.TenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(webhook.TenantId),
            webhook, plainSecret, ct);

    public async Task SaveAsync(TenantScope tenantScope, Webhook webhook, string plainSecret, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, webhook.TenantId, "webhook.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);

        var encrypted = _cipher.Encrypt(plainSecret ?? string.Empty);

        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.webhook_endpoints
                (id, tenant_id, event_type, target_url, secret_mask, secret_encrypted,
                 secret_updated_at, is_active, created_by, created_at)
            VALUES
                (@id, @t, @evt, @url, @mask, @enc, @secat, @active, @by, @created)
            ON CONFLICT (id) DO UPDATE SET
                event_type        = EXCLUDED.event_type,
                target_url        = EXCLUDED.target_url,
                secret_mask       = EXCLUDED.secret_mask,
                secret_encrypted  = EXCLUDED.secret_encrypted,
                secret_updated_at = EXCLUDED.secret_updated_at,
                is_active         = EXCLUDED.is_active", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = webhook.Id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = webhook.TenantId;
        cmd.Parameters.Add("@evt", NpgsqlDbType.Text).Value = webhook.EventType;
        cmd.Parameters.Add("@url", NpgsqlDbType.Text).Value = webhook.TargetUrl;
        cmd.Parameters.Add("@mask", NpgsqlDbType.Text).Value = webhook.Secret?.Mask ?? string.Empty;
        cmd.Parameters.Add("@enc", NpgsqlDbType.Text).Value = encrypted;
        cmd.Parameters.Add("@secat", NpgsqlDbType.TimestampTz).Value =
            webhook.Secret is null || !webhook.Secret.IsConfigured
                ? DBNull.Value : (object)webhook.Secret.UpdatedAtUtc;
        cmd.Parameters.Add("@active", NpgsqlDbType.Boolean).Value = webhook.IsActive;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = webhook.CreatedBy;
        cmd.Parameters.Add("@created", NpgsqlDbType.TimestampTz).Value = webhook.CreatedAtUtc;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task UpdateActiveAsync(Guid tenantId, Guid webhookId, bool isActive, CancellationToken ct = default) =>
        UpdateActiveAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), webhookId, isActive, ct);

    public async Task UpdateActiveAsync(TenantScope tenantScope, Guid webhookId, bool isActive, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"UPDATE kompasos.webhook_endpoints
                 SET is_active = @a
               WHERE id = @id AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = webhookId;
        cmd.Parameters.Add("@a", NpgsqlDbType.Boolean).Value = isActive;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static Webhook Read(NpgsqlDataReader r)
    {
        var mask = r.IsDBNull(4) ? string.Empty : r.GetString(4);
        var maskAt = r.IsDBNull(5) ? DateTimeOffset.MinValue : r.GetFieldValue<DateTimeOffset>(5);
        var handle = mask.Length > 0 ? new SecretHandle(mask, maskAt) : SecretHandle.None;
        return Webhook.Hydrate(
            id: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            eventType: r.GetString(2),
            targetUrl: r.GetString(3),
            secret: handle,
            isActive: r.GetBoolean(6),
            createdBy: r.GetGuid(7),
            createdAtUtc: r.GetFieldValue<DateTimeOffset>(8));
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'webhook_endpoints')", conn);
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        _tableExists = exists;
        if (!exists)
            throw new NotSupportedException(
                "kompasos.webhook_endpoints cədvəli mövcud deyil — DDL-i tətbiq et (CLAUDE.md §7).");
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
