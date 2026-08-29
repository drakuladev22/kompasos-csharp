using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Plugins;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 1 — <c>kompasos.plugins</c> real port.
/// <para>
/// <b>Sətir yalnız INSERT-lə yaradılır (aqreqat invariantı):</b> imzasız plugin
/// domendə heç vaxt qurulmadığı üçün UPDATE `installed_by`-i «dəyişdirməyə» icazə vermir —
/// yalnız <c>status</c>, <c>last_changed_by</c>, <c>last_changed_at</c> upsert edilir.
/// </para>
/// <para>
/// <b>Wave 9 Batch B tenant scope:</b> <c>OpenScopedAsync</c> GUC-lar qurur; WHERE
/// <c>(@tenantId::uuid IS NULL OR tenant_id = @tenantId)</c> defense-in-depth. Save-də scope
/// plugin.TenantId ilə tutuşdurulur (cross-tenant install cəhdi fail-closed).
/// </para>
/// </summary>
public sealed class SupabasePluginRegistry : TenantScopedRepositoryBase, IPluginRegistry
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabasePluginRegistry> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tableExists;

    public SupabasePluginRegistry(IConfigManager config, ILogger<SupabasePluginRegistry> log)
    {
        _config = config;
        _log = log;
    }

    private const string SelectColumns = @"
        SELECT id, tenant_id, name, version, publisher, capabilities, digest,
               status, package_path, installed_by, installed_at,
               last_changed_by, last_changed_at
        FROM kompasos.plugins";

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<Plugin>> ListAsync(Guid tenantId, CancellationToken ct = default) =>
        ListAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), ct);

    public async Task<IReadOnlyList<Plugin>> ListAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<Plugin>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE (@t::uuid IS NULL OR tenant_id = @t) ORDER BY installed_at", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<Plugin?> GetAsync(Guid tenantId, Guid pluginId, CancellationToken ct = default) =>
        GetAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), pluginId, ct);

    public async Task<Plugin?> GetAsync(TenantScope tenantScope, Guid pluginId, CancellationToken ct = default)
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
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = pluginId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    public Task SaveAsync(Plugin plugin, CancellationToken ct = default) =>
        SaveAsync(
            plugin.TenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(plugin.TenantId),
            plugin, ct);

    public async Task SaveAsync(TenantScope tenantScope, Plugin plugin, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, plugin.TenantId, "plugin.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);

        var caps = plugin.Manifest.Capabilities is null
            ? Array.Empty<string>()
            : System.Linq.Enumerable.ToArray(plugin.Manifest.Capabilities);

        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.plugins
                (id, tenant_id, name, version, publisher, capabilities, digest,
                 status, package_path, installed_by, installed_at,
                 last_changed_by, last_changed_at)
            VALUES
                (@id, @t, @name, @ver, @pub, @caps, @digest,
                 @status, @path, @by, @at, @cby, @cat)
            ON CONFLICT (id) DO UPDATE SET
                status          = EXCLUDED.status,
                last_changed_by = EXCLUDED.last_changed_by,
                last_changed_at = EXCLUDED.last_changed_at", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = plugin.Id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = plugin.TenantId;
        cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = plugin.Manifest.Name;
        cmd.Parameters.Add("@ver", NpgsqlDbType.Text).Value = plugin.Manifest.Version;
        cmd.Parameters.Add("@pub", NpgsqlDbType.Text).Value = plugin.Manifest.Publisher;
        cmd.Parameters.Add("@caps", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = caps;
        cmd.Parameters.Add("@digest", NpgsqlDbType.Text).Value = plugin.Digest;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(plugin.Status);
        cmd.Parameters.Add("@path", NpgsqlDbType.Text).Value = plugin.PackagePath;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = plugin.InstalledBy;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = plugin.InstalledAtUtc;
        AddNullableGuid(cmd, "@cby", plugin.LastChangedBy);
        AddNullableTimestamp(cmd, "@cat", plugin.LastChangedAtUtc);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task RemoveAsync(Guid tenantId, Guid pluginId, CancellationToken ct = default) =>
        RemoveAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), pluginId, ct);

    public async Task RemoveAsync(TenantScope tenantScope, Guid pluginId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "DELETE FROM kompasos.plugins WHERE id = @id AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = pluginId;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static Plugin Read(NpgsqlDataReader r)
    {
        var capsRaw = r.IsDBNull(5) ? Array.Empty<string>() : r.GetFieldValue<string[]>(5);
        var manifest = new PluginManifest(
            Name: r.GetString(2),
            Version: r.GetString(3),
            Publisher: r.GetString(4),
            Capabilities: capsRaw);
        return Plugin.Hydrate(
            pluginId: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            manifest: manifest,
            digest: r.GetString(6),
            status: StatusFromDb(r.GetString(7)),
            packagePath: r.GetString(8),
            installedBy: r.GetGuid(9),
            installedAtUtc: r.GetFieldValue<DateTimeOffset>(10),
            lastChangedBy: r.IsDBNull(11) ? (Guid?)null : r.GetGuid(11),
            lastChangedAtUtc: r.IsDBNull(12) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(12));
    }

    private static void AddNullableGuid(NpgsqlCommand cmd, string name, Guid? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.Uuid).Value = (object?)value ?? DBNull.Value;

    private static void AddNullableTimestamp(NpgsqlCommand cmd, string name, DateTimeOffset? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.TimestampTz).Value = (object?)value ?? DBNull.Value;

    private static string StatusToDb(PluginStatus s) => s switch
    {
        PluginStatus.PendingApproval => "PENDING_APPROVAL",
        PluginStatus.Approved => "APPROVED",
        PluginStatus.Disabled => "DISABLED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum plugin statusu."),
    };

    private static PluginStatus StatusFromDb(string s) => s switch
    {
        "PENDING_APPROVAL" => PluginStatus.PendingApproval,
        "APPROVED" => PluginStatus.Approved,
        "DISABLED" => PluginStatus.Disabled,
        _ => throw new NotSupportedException($"Naməlum plugin statusu DB-dən gəldi: {s}"),
    };

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'plugins')", conn);
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        _tableExists = exists;
        if (!exists)
            throw new NotSupportedException(
                "kompasos.plugins cədvəli mövcud deyil — DDL-i tətbiq et (CLAUDE.md §7).");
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

/// <summary>
/// SPEC bölmə 1 — HMAC-SHA256 əsaslı real imza yoxlayıcı.
/// <para>
/// <b>Niyə HMAC, nə üçün X.509 deyil:</b> KompasOS özünə-host quraşdırılan sistemdir; hər müştəri
/// üçün ayrıca sertifikat autoritəsi qurmaq lazımsız yükdür. Müştəri paket digest-inə vendorun
/// paylaşdığı simmetrik açarla HMAC hesablayır (`signature_hex`) — biz aynı açarla təsdiqləyirik.
/// Sonrakı iterasiyada Ed25519-ə keçmək olar; interface eyni qalır (Reason sahəsi «alqoritm»
/// istinadını daşıya bilər).
/// </para>
/// </summary>
public sealed class HmacPluginSignatureVerifier : IPluginSignatureVerifier
{
    private readonly string _sharedSecret;

    public HmacPluginSignatureVerifier(string sharedSecret)
    {
        if (string.IsNullOrWhiteSpace(sharedSecret))
            throw new ArgumentException("Plugin imza açarı boş ola bilməz.", nameof(sharedSecret));
        _sharedSecret = sharedSecret;
    }

    public async Task<PluginSignatureResult> VerifyAsync(
        string packagePath, PluginManifest manifest, string signatureHex, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(packagePath))
            return new PluginSignatureResult(false, string.Empty, "package_path boşdur");
        if (!File.Exists(packagePath))
            return new PluginSignatureResult(false, string.Empty, "paket faylı tapılmadı");
        if (string.IsNullOrWhiteSpace(signatureHex))
            return new PluginSignatureResult(false, string.Empty, "signature_hex boşdur");

        await using var fs = File.OpenRead(packagePath);
        byte[] digestBytes;
        using (var sha = SHA256.Create())
        {
            digestBytes = await sha.ComputeHashAsync(fs, ct).ConfigureAwait(false);
        }
        var digest = Convert.ToHexString(digestBytes).ToLowerInvariant();

        var key = System.Text.Encoding.UTF8.GetBytes(_sharedSecret);
        using var hmac = new HMACSHA256(key);
        // İmzaya manifest kontekstini də daxil edirik ki, eyni digest başqa manifest üçün
        // yenidən istifadə oluna bilməsin (`digest||name||version` seed).
        var seed = System.Text.Encoding.UTF8.GetBytes($"{digest}||{manifest.Name}||{manifest.Version}");
        var expected = hmac.ComputeHash(seed);
        var expectedHex = Convert.ToHexString(expected).ToLowerInvariant();

        byte[] providedBytes;
        try { providedBytes = Convert.FromHexString(signatureHex); }
        catch (FormatException) { return new PluginSignatureResult(false, digest, "signature_hex səhv formatdadır"); }

        // Sabit-vaxtlı müqayisə — timing attack-a qarşı.
        var ok = providedBytes.Length == expected.Length
            && CryptographicOperations.FixedTimeEquals(providedBytes, expected);

        return ok
            ? new PluginSignatureResult(true, digest, Reason: "HMAC-SHA256")
            : new PluginSignatureResult(false, digest, Reason: $"imza uyğunsuzluğu (gözlənilən={expectedHex[..8]}…)");
    }
}
