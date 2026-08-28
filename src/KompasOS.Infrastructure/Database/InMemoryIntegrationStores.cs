using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Branding;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Domain.Infrastructure;
using KompasOS.Core.Domain.Notifications;
using KompasOS.Core.Domain.Plugins;
using KompasOS.Core.Domain.Security;
using KompasOS.Core.Domain.Webhooks;
using KompasOS.Core.Interfaces;

namespace KompasOS.Infrastructure.Database;

// Bu fayl inteqrasiya klasterinin (Telegram, Plugin, ERP, Webhook, Branding,
// FirstRun, DBSwitch) in-memory fallback impl-lərini saxlayır. Real Supabase
// repository-ləri fərqli fayllardadır (Supabase*Repository.cs). Bu impl-lərin
// vəzifəsi: DI konteynerin dərhal boot olması və Core.Tests/Application testləri
// üçün real DB tələb etməmək. Restart-da bütün məlumat itir.

/// <summary>
/// SPEC CHAT-1 Faza 3 — <see cref="ITelegramConfigRepository"/> in-memory fallback.
/// <para>
/// <b>Plain token yaddaşda qalmır (SEC-016):</b> yalnız <see cref="SecretHandle"/>
/// (mask + yenilənmə vaxtı) saxlanılır. Bu impl audit-ə maskalanmış tokendan
/// başqa heç nə çıxarmır — real Supabase impl-i də eyni davranışa uyğunlaşır.
/// </para>
/// </summary>
public sealed class InMemoryTelegramConfigRepository : ITelegramConfigRepository
{
    private readonly ConcurrentDictionary<Guid, TelegramConfig> _byTenant = new();

    public Task<TelegramConfig?> GetAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult<TelegramConfig?>(_byTenant.TryGetValue(tenantId, out var c) ? c : null);

    public Task SaveReplacementAsync(
        Guid tenantId, TelegramReplacementIntent intent,
        Guid updatedBy, DateTimeOffset atUtc, CancellationToken ct = default)
    {
        // Plain-text token BİLƏRƏKDƏN atılır — in-memory impl yalnız mask handle-ı saxlayır.
        var handle = new SecretHandle(intent.TokenMask, atUtc);
        var hydrated = TelegramConfig.Hydrate(tenantId, handle, intent.ChatId, intent.IsActive, updatedBy, atUtc);
        _byTenant[tenantId] = hydrated;
        return Task.CompletedTask;
    }

    public Task SetActiveAsync(
        Guid tenantId, bool isActive, Guid updatedBy, DateTimeOffset atUtc, CancellationToken ct = default)
    {
        _byTenant.AddOrUpdate(
            tenantId,
            addValueFactory: _ =>
            {
                var empty = TelegramConfig.Empty(tenantId);
                empty.SetActive(isActive, updatedBy, atUtc);
                empty.CollectEvents();   // artıq işlədilməyəcək — sadəcə buferi boşalt.
                return empty;
            },
            updateValueFactory: (_, existing) =>
            {
                existing.SetActive(isActive, updatedBy, atUtc);
                existing.CollectEvents();
                return existing;
            });
        return Task.CompletedTask;
    }
}

/// <summary>SPEC bölmə 1 — <see cref="IPluginRegistry"/> in-memory fallback.</summary>
public sealed class InMemoryPluginRegistry : IPluginRegistry
{
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Plugin), Plugin> _byId = new();

    public Task<IReadOnlyList<Plugin>> ListAsync(Guid tenantId, CancellationToken ct = default)
    {
        var list = _byId
            .Where(kv => kv.Key.Tenant == tenantId)
            .Select(kv => kv.Value)
            .ToList();
        return Task.FromResult<IReadOnlyList<Plugin>>(list);
    }

    public Task<Plugin?> GetAsync(Guid tenantId, Guid pluginId, CancellationToken ct = default) =>
        Task.FromResult<Plugin?>(_byId.TryGetValue((tenantId, pluginId), out var p) ? p : null);

    public Task SaveAsync(Plugin plugin, CancellationToken ct = default)
    {
        _byId[(plugin.TenantId, plugin.Id)] = plugin;
        // AggregateRoot event-lərini boşalt — in-memory impl dispatcher-ə birbaşa qoşulmur,
        // hadisələr use-case tərəfində CollectEvents ilə oxunur; ikinci dəfə oxunmasın deyə
        // aqreqata toxunmuruq — save-dən sonra use case özü artıq CollectEvents çağırmışdır.
        return Task.CompletedTask;
    }

    public Task RemoveAsync(Guid tenantId, Guid pluginId, CancellationToken ct = default)
    {
        _byId.TryRemove((tenantId, pluginId), out _);
        return Task.CompletedTask;
    }
}

/// <summary>
/// SPEC bölmə 1 — İmza yoxlaması üçün in-memory fallback.
/// <para>
/// <b>Test/dev üçündür:</b> hər çağırış «doğrulanmış» qaytarır və digest üçün paket faylının
/// SHA-256-sını hesablayır. Real impl X.509/ED25519 imzasını yoxlayacaq — bax
/// <see cref="Sha256PluginSignatureVerifier"/>.
/// </para>
/// </summary>
public sealed class InMemoryPluginSignatureVerifier : IPluginSignatureVerifier
{
    public async Task<PluginSignatureResult> VerifyAsync(
        string packagePath, PluginManifest manifest, string signatureHex, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(packagePath))
            return new PluginSignatureResult(false, string.Empty, "package_path boşdur");
        if (!System.IO.File.Exists(packagePath))
            return new PluginSignatureResult(false, string.Empty, "paket faylı tapılmadı");

        using var stream = System.IO.File.OpenRead(packagePath);
        using var sha = System.Security.Cryptography.SHA256.Create();
        var hash = await sha.ComputeHashAsync(stream, ct).ConfigureAwait(false);
        var digest = Convert.ToHexString(hash).ToLowerInvariant();
        return new PluginSignatureResult(true, digest, Reason: null);
    }
}

/// <summary>SPEC bölmə 7 — <see cref="IErpServerRepository"/> in-memory fallback.</summary>
public sealed class InMemoryErpServerRepository : IErpServerRepository
{
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Server), ErpServer> _byId = new();
    // Backup zənciri: hər server üçün son 5 snapshot (LIFO). Real impl `erp_server_backup` cədvəlinə yazacaq.
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Server), Stack<ErpServer>> _backups = new();

    public Task<IReadOnlyList<ErpServer>> ListAsync(Guid tenantId, CancellationToken ct = default)
    {
        var list = _byId
            .Where(kv => kv.Key.Tenant == tenantId)
            .Select(kv => kv.Value)
            .ToList();
        return Task.FromResult<IReadOnlyList<ErpServer>>(list);
    }

    public Task<ErpServer?> GetAsync(Guid tenantId, Guid serverId, CancellationToken ct = default) =>
        Task.FromResult<ErpServer?>(_byId.TryGetValue((tenantId, serverId), out var s) ? s : null);

    public Task SaveAsync(ErpServer server, CancellationToken ct = default)
    {
        _byId[(server.TenantId, server.Id)] = server;
        return Task.CompletedTask;
    }

    public Task BackupAsync(Guid tenantId, Guid serverId, CancellationToken ct = default)
    {
        if (!_byId.TryGetValue((tenantId, serverId), out var current)) return Task.CompletedTask;
        var stack = _backups.GetOrAdd((tenantId, serverId), _ => new Stack<ErpServer>());
        lock (stack)
        {
            stack.Push(current);
            // Uzun tarix in-memory-də mənasızdır — 5 son snapshot kifayətdir.
            while (stack.Count > 5)
            {
                var trimmed = stack.ToArray();
                stack.Clear();
                for (var i = 0; i < 5; i++) stack.Push(trimmed[i]);
                break;
            }
        }
        return Task.CompletedTask;
    }

    public Task<ErpServer?> RestoreLastBackupAsync(
        Guid tenantId, Guid serverId, Guid actorId, DateTimeOffset atUtc, CancellationToken ct = default)
    {
        if (!_backups.TryGetValue((tenantId, serverId), out var stack)) return Task.FromResult<ErpServer?>(null);
        ErpServer? snapshot = null;
        lock (stack)
        {
            if (stack.Count == 0) return Task.FromResult<ErpServer?>(null);
            snapshot = stack.Pop();
        }
        _byId[(tenantId, serverId)] = snapshot!;
        return Task.FromResult<ErpServer?>(snapshot);
    }
}

/// <summary>SPEC v2 Faza 12.2 — <see cref="IWebhookRepository"/> in-memory fallback.</summary>
public sealed class InMemoryWebhookRepository : IWebhookRepository
{
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Webhook), Webhook> _byId = new();

    public Task<IReadOnlyList<Webhook>> ListAsync(Guid tenantId, CancellationToken ct = default)
    {
        var list = _byId
            .Where(kv => kv.Key.Tenant == tenantId)
            .Select(kv => kv.Value)
            .ToList();
        return Task.FromResult<IReadOnlyList<Webhook>>(list);
    }

    public Task<Webhook?> GetAsync(Guid tenantId, Guid webhookId, CancellationToken ct = default) =>
        Task.FromResult<Webhook?>(_byId.TryGetValue((tenantId, webhookId), out var w) ? w : null);

    public Task SaveAsync(Webhook webhook, string plainSecret, CancellationToken ct = default)
    {
        // Plain secret in-memory impl-də saxlanmır — handle onsuz da mask daşıyır, dispatcher
        // sonrakı iterasiyada plain-i şifrələnmiş formada oxuyacaq.
        _byId[(webhook.TenantId, webhook.Id)] = webhook;
        return Task.CompletedTask;
    }

    public Task UpdateActiveAsync(Guid tenantId, Guid webhookId, bool isActive, CancellationToken ct = default)
    {
        // İnvariant: aqreqatın Activate/Deactivate metodu vaxt + actor tələb edir. Toggle-nun
        // aqreqat-səviyyəli auditi use-case-ə düşür; in-memory impl sadəcə state güzgüsüdür və
        // audit üçün lazımi kontekst olmadığı üçün heç nə yazmır (real DB impl-i `UPDATE ... SET is_active`).
        if (!_byId.TryGetValue((tenantId, webhookId), out var existing)) return Task.CompletedTask;
        var rehydrated = Webhook.Hydrate(existing.Id, existing.TenantId, existing.EventType,
            existing.TargetUrl, existing.Secret, isActive, existing.CreatedBy, existing.CreatedAtUtc);
        _byId[(tenantId, webhookId)] = rehydrated;
        return Task.CompletedTask;
    }
}

/// <summary>SPEC TENANT-1 Faza 2 — <see cref="ITenantBrandingRepository"/> in-memory fallback.</summary>
public sealed class InMemoryTenantBrandingRepository : ITenantBrandingRepository
{
    private readonly ConcurrentDictionary<Guid, TenantBranding> _byTenant = new();

    public Task<TenantBranding?> GetAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult<TenantBranding?>(_byTenant.TryGetValue(tenantId, out var b) ? b : null);

    public Task SaveAsync(TenantBranding branding, CancellationToken ct = default)
    {
        _byTenant[branding.TenantId] = branding;
        return Task.CompletedTask;
    }
}

/// <summary>SPEC bölmə 7 — <see cref="IFirstRunEmployeeWriter"/> in-memory fallback.</summary>
public sealed class InMemoryFirstRunEmployeeWriter : IFirstRunEmployeeWriter
{
    private readonly ConcurrentDictionary<Guid, EmployeeRow> _rows = new();

    public Task CreateAsync(
        Guid employeeId, Guid tenantId, Guid positionId, string firstName, string lastName,
        Guid? storeId, string username, string? notificationEmail, string rawPassword,
        bool mustChangePassword, CancellationToken ct = default)
    {
        // Raw password in-memory-də saxlanmır — real impl PIN hasher-ə ötürəcək. Burada yalnız
        // «yaradıldı» faktını qeyd edirik ki, `CountActiveExecutivesAsync` işləsin.
        _rows[employeeId] = new EmployeeRow(employeeId, tenantId, positionId, IsActive: true);
        return Task.CompletedTask;
    }

    public Task<int> CountActiveExecutivesAsync(Guid tenantId, CancellationToken ct = default)
    {
        // In-memory sadələşdirmə: bütün aktiv sətirlər «icraedici» sayılır. Real impl
        // `position_permissions.role_code IN ('ROOT','CEO')` süzgəci qoyacaq.
        var count = _rows.Values.Count(r => r.TenantId == tenantId && r.IsActive);
        return Task.FromResult(count);
    }

    private sealed record EmployeeRow(Guid EmployeeId, Guid TenantId, Guid PositionId, bool IsActive);
}

/// <summary>SPEC bölmə 7 — <see cref="IFirstRunStoreWriter"/> in-memory fallback.</summary>
public sealed class InMemoryFirstRunStoreWriter : IFirstRunStoreWriter
{
    private readonly ConcurrentDictionary<(Guid Tenant, string Code), Guid> _byCode = new(
        new TenantCodeComparer());

    public Task CreateAsync(
        Guid storeId, Guid tenantId, string code, string name, string brand, string address,
        CancellationToken ct = default)
    {
        _byCode[(tenantId, code)] = storeId;
        return Task.CompletedTask;
    }

    public Task<Guid?> GetIdByCodeAsync(Guid tenantId, string code, CancellationToken ct = default) =>
        Task.FromResult<Guid?>(_byCode.TryGetValue((tenantId, code), out var id) ? id : null);

    private sealed class TenantCodeComparer : IEqualityComparer<(Guid Tenant, string Code)>
    {
        public bool Equals((Guid Tenant, string Code) x, (Guid Tenant, string Code) y) =>
            x.Tenant == y.Tenant && string.Equals(x.Code, y.Code, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((Guid Tenant, string Code) obj) =>
            HashCode.Combine(obj.Tenant, obj.Code?.ToUpperInvariant() ?? string.Empty);
    }
}

/// <summary>SPEC bölmə 7 — <see cref="IFirstRunPositionLookup"/> in-memory fallback.</summary>
public sealed class InMemoryFirstRunPositionLookup : IFirstRunPositionLookup
{
    // Sabit demo xəritə — real impl `positions` cədvəlindən oxuyacaq. Kod dəyişməzsə
    // sihirbaz həmişə eyni pozisiya id-lərini tapır (deterministik test).
    private static readonly Dictionary<string, Guid> DefaultByCode = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ROOT"] = Guid.Parse("00000000-0000-0000-0000-000000000001"),
        ["CEO"] = Guid.Parse("00000000-0000-0000-0000-000000000002"),
        ["HR_ADMIN"] = Guid.Parse("00000000-0000-0000-0000-000000000003"),
        ["STORE_MANAGER"] = Guid.Parse("00000000-0000-0000-0000-000000000004"),
        ["SELLER"] = Guid.Parse("00000000-0000-0000-0000-000000000005"),
    };

    public Task<Guid?> GetPositionIdByRoleCodeAsync(Guid tenantId, string roleCode, CancellationToken ct = default)
    {
        return Task.FromResult<Guid?>(
            DefaultByCode.TryGetValue(roleCode ?? string.Empty, out var id) ? id : null);
    }
}

/// <summary>SPEC bölmə 7 — <see cref="ITenantProvisioning"/> in-memory fallback.</summary>
public sealed class InMemoryTenantProvisioning : ITenantProvisioning
{
    private readonly ConcurrentDictionary<Guid, bool> _existing = new();

    public Task<bool> EnsureSelfHostedTenantAsync(
        Guid tenantId, string name, string contactEmail, CancellationToken ct = default)
    {
        var created = _existing.TryAdd(tenantId, true);
        return Task.FromResult(created);
    }
}

/// <summary>SPEC bölmə 2 — <see cref="IDbEndpointRepository"/> in-memory fallback.</summary>
public sealed class InMemoryDbEndpointRepository : IDbEndpointRepository
{
    private readonly ConcurrentDictionary<Guid, DbEndpoint> _byId = new();

    public Task<IReadOnlyList<DbEndpoint>> ListAsync(Guid tenantId, CancellationToken ct = default)
    {
        var list = _byId.Values.Where(e => e.TenantId == tenantId).ToList();
        return Task.FromResult<IReadOnlyList<DbEndpoint>>(list);
    }

    public Task<DbEndpoint?> GetActiveAsync(Guid tenantId, CancellationToken ct = default)
    {
        var active = _byId.Values.FirstOrDefault(e => e.TenantId == tenantId && e.IsActive);
        return Task.FromResult<DbEndpoint?>(active);
    }

    public Task SaveAsync(DbEndpoint endpoint, CancellationToken ct = default)
    {
        // Ən çoxu bir aktiv sətir invariantı: aktiv gələn sətir olsa, digər eyni-tenant sətirləri
        // deaktivə çevrilir. Record immutable olduğu üçün yenilənmiş kopyalar qururuq.
        if (endpoint.IsActive)
        {
            foreach (var kv in _byId)
            {
                if (kv.Value.TenantId == endpoint.TenantId && kv.Value.Id != endpoint.Id && kv.Value.IsActive)
                {
                    _byId[kv.Key] = kv.Value with { IsActive = false };
                }
            }
        }
        _byId[endpoint.Id] = endpoint;
        return Task.CompletedTask;
    }
}

/// <summary>
/// SPEC bölmə 2 — <see cref="IDatabaseMigrator"/> in-memory fallback.
/// <para>
/// Real miqrasiya <c>pg_dump/pg_restore</c> və ya logical replication ilə həyata keçir;
/// bu impl yalnız `Checksum`-un deterministik olmasına arxalanan test axını üçün. Copy/Switch
/// no-op-dur, Rollback yalnız log-a düşür.
/// </para>
/// </summary>
public sealed class InMemoryDatabaseMigrator : IDatabaseMigrator
{
    public Task<string> ChecksumAsync(DbEndpoint endpoint, CancellationToken ct = default)
    {
        // Deterministik — eyni endpoint həmişə eyni checksum verir. Real impl `SELECT
        // pg_class.relfrozenxid, pg_stat_user_tables.n_live_tup ...` kimi struktur hash yığacaq.
        var seed = $"{endpoint.Kind}:{endpoint.Id:N}:{endpoint.DisplayName}";
        var bytes = System.Text.Encoding.UTF8.GetBytes(seed);
        var hash = System.Security.Cryptography.SHA256.HashData(bytes);
        return Task.FromResult(Convert.ToHexString(hash).ToLowerInvariant());
    }

    public Task CopyAsync(DbEndpoint source, DbEndpoint destination, CancellationToken ct = default)
    {
        // Copy no-op — in-memory rejimdə real bayt köçürməsi yoxdur.
        return Task.CompletedTask;
    }

    public Task SwitchActiveAsync(DbEndpoint destination, CancellationToken ct = default)
    {
        // Bağlantı sətrinin dəyişməsi endpoint repository-nin işidir — bu port sadəcə orkestratordur.
        return Task.CompletedTask;
    }

    public Task RollbackAsync(DbEndpoint source, string reason, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }
}

/// <summary>SPEC bölmə 2 — <see cref="IReadOnlyModeController"/> in-memory fallback.</summary>
public sealed class InMemoryReadOnlyModeController : IReadOnlyModeController
{
    private readonly ConcurrentDictionary<Guid, string> _reasons = new();

    public Task<bool> IsReadOnlyAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(_reasons.ContainsKey(tenantId));

    public Task EnterReadOnlyAsync(Guid tenantId, string reason, CancellationToken ct = default)
    {
        _reasons[tenantId] = reason ?? string.Empty;
        return Task.CompletedTask;
    }

    public Task LeaveReadOnlyAsync(Guid tenantId, CancellationToken ct = default)
    {
        _reasons.TryRemove(tenantId, out _);
        return Task.CompletedTask;
    }
}

/// <summary>SPEC bölmə 2 — <see cref="IOfflineBufferDrain"/> in-memory fallback.</summary>
public sealed class InMemoryOfflineBufferDrain : IOfflineBufferDrain
{
    private readonly ConcurrentDictionary<Guid, int> _pending = new();

    public Task<int> PendingCountAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(_pending.TryGetValue(tenantId, out var c) ? c : 0);

    public Task<int> FlushAsync(Guid tenantId, CancellationToken ct = default)
    {
        _pending[tenantId] = 0;
        return Task.FromResult(0);
    }
}

/// <summary>SPEC bölmə 2 — <see cref="IMigrationEventLog"/> in-memory fallback.</summary>
public sealed class InMemoryMigrationEventLog : IMigrationEventLog
{
    private readonly ConcurrentDictionary<Guid, MigrationEventRecord> _byId = new();

    public Task<Guid> StartAsync(
        Guid tenantId, Guid initiatedBy, DbEndpoint source, DbEndpoint destination,
        DateTimeOffset windowStartUtc, CancellationToken ct = default)
    {
        var id = Guid.NewGuid();
        _byId[id] = new MigrationEventRecord(
            id, tenantId, initiatedBy, source, destination, windowStartUtc,
            null, MigrationStatus.InProgress, null, null, false, false);
        return Task.FromResult(id);
    }

    public Task FinishAsync(
        Guid eventId, MigrationStatus status, ChecksumPair? checksums, bool bufferFlushed,
        bool rolledBack, string? rollbackReason, DateTimeOffset windowEndUtc,
        CancellationToken ct = default)
    {
        if (!_byId.TryGetValue(eventId, out var row)) return Task.CompletedTask;
        _byId[eventId] = row with
        {
            EndedAtUtc = windowEndUtc,
            Status = status,
            Checksums = checksums,
            RollbackReason = rollbackReason,
            BufferFlushed = bufferFlushed,
            RolledBack = rolledBack,
        };
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<MigrationEventRow>> HistoryAsync(Guid tenantId, CancellationToken ct = default)
    {
        var list = _byId.Values
            .Where(r => r.TenantId == tenantId)
            .OrderByDescending(r => r.StartedAtUtc)
            .Select(r => new MigrationEventRow(
                r.EventId, r.StartedAtUtc, r.EndedAtUtc,
                r.Source.Kind, r.Destination.Kind, r.Status, r.RollbackReason))
            .ToList();
        return Task.FromResult<IReadOnlyList<MigrationEventRow>>(list);
    }

    private sealed record MigrationEventRecord(
        Guid EventId, Guid TenantId, Guid InitiatedBy, DbEndpoint Source, DbEndpoint Destination,
        DateTimeOffset StartedAtUtc, DateTimeOffset? EndedAtUtc, MigrationStatus Status,
        ChecksumPair? Checksums, string? RollbackReason, bool BufferFlushed, bool RolledBack);
}
