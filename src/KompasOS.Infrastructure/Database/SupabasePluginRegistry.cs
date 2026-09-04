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
    private bool? _tableExists;

    public SupabasePluginRegistry(IConfigManager config, ILogger<SupabasePluginRegistry> log)
    {
        _config = config;
        _log = log;
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // FAZA 6 / C-09 — ALTI SÜTUN ADI DÜZƏLDİLDİ.
    //
    // Kod `capabilities`, `digest`, `installed_by`, `installed_at`, `last_changed_by`,
    // `last_changed_at` sütunlarını işlədirdi; canlı `kompasos.plugins`-də (13 sütun)
    // BUNLARIN HEÇ BİRİ YOXDUR. Doğru dəst: `signature`, `signature_verified`, `manifest`
    // (jsonb), `approved_by`, `approved_at`, `created_at`, `package_path`.
    // Nəticə: plugin siyahısı da, quraşdırma da `42703` ilə düşürdü.
    //
    // Xəritə:
    //   Digest            → signature
    //   LastChangedBy/At  → approved_by / approved_at   (dəyişikliyi edən = təsdiq edən)
    //   InstalledAtUtc    → created_at
    //   Capabilities      → manifest->'capabilities'    (canlıda ayrıca text[] sütunu yoxdur)
    //   InstalledBy       → manifest->>'installed_by'   (sütun yoxdur; manifest jsonb-dir
    //                        və məhz sərbəst metadata yeridir — dəyər İTMİR)
    //
    // `chk_plugin_approved` CHECK-i APPROVED sətirdə `signature_verified AND approved_by
    // IS NOT NULL` tələb edir; hər ikisi aşağıda açıq şəkildə təmin olunur.
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>Oxu sütunları — canlı sxemə kilidlənib (test yoxlayır).</summary>
    public const string SelectColumns = @"
        SELECT id, tenant_id, name, version, publisher,
               COALESCE(manifest->'capabilities', '[]'::jsonb) AS capabilities,
               signature, status, package_path,
               manifest->>'installed_by' AS installed_by, created_at,
               approved_by, approved_at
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
            SelectColumns + " WHERE (@t::uuid IS NULL OR tenant_id = @t) ORDER BY created_at", session.Connection);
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

        // `chk_plugin_approved`: APPROVED sətirdə `approved_by` NULL ola bilməz. Xam `23514`
        // yerinə oxunaqlı səbəb verilir — kim təsdiqlədiyi bilinmədən plugin təsdiqlənə bilməz.
        if (plugin.Status == PluginStatus.Approved && plugin.LastChangedBy is null)
            throw new InvalidOperationException(
                "Təsdiqlənmiş plugin üçün təsdiq edən aktor məlum olmalıdır "
                + "(kompasos.plugins.chk_plugin_approved qaydası).");

        await using var cmd = new NpgsqlCommand(UpsertSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = plugin.Id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = plugin.TenantId;
        cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = plugin.Manifest.Name;
        cmd.Parameters.Add("@ver", NpgsqlDbType.Text).Value = plugin.Manifest.Version;
        cmd.Parameters.Add("@pub", NpgsqlDbType.Text).Value = plugin.Manifest.Publisher;
        cmd.Parameters.Add("@manifest", NpgsqlDbType.Jsonb).Value = SerializeManifest(plugin);
        cmd.Parameters.Add("@sig", NpgsqlDbType.Text).Value = plugin.Digest;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(plugin.Status);
        cmd.Parameters.Add("@path", NpgsqlDbType.Text).Value = plugin.PackagePath;
        AddNullableGuid(cmd, "@cby", plugin.LastChangedBy);
        AddNullableTimestamp(cmd, "@cat", plugin.LastChangedAtUtc);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Yazı sorğusu — canlı sütun dəsti.
    /// <para>
    /// <c>signature_verified</c> həmişə <c>TRUE</c> yazılır, çünki <see cref="Plugin"/>
    /// aqreqatı imzasız (boş <c>Digest</c>) plugin-i ÜMUMİYYƏTLƏ yaratmır — sətir bura
    /// çatıbsa imza artıq yoxlanılıb. Sütun <c>chk_plugin_approved</c> CHECK-i üçün lazımdır.
    /// </para>
    /// <para>
    /// <c>created_at</c> göndərilmir: DB defoltu (server saatı) TIME-1 qaydasına uyğundur.
    /// <c>name</c>/<c>version</c> DO UPDATE-də toxunulmur — onlar
    /// <c>plugins_tenant_id_name_version_key</c> UNIQUE-inin hissəsidir.
    /// </para>
    /// </summary>
    public const string UpsertSql = @"
        INSERT INTO kompasos.plugins
            (id, tenant_id, name, version, publisher, manifest, signature,
             signature_verified, status, package_path, approved_by, approved_at)
        VALUES
            (@id, @t, @name, @ver, @pub, @manifest, @sig,
             TRUE, @status, @path, @cby, @cat)
        ON CONFLICT (id) DO UPDATE SET
            publisher   = EXCLUDED.publisher,
            manifest    = EXCLUDED.manifest,
            status      = EXCLUDED.status,
            approved_by = EXCLUDED.approved_by,
            approved_at = EXCLUDED.approved_at";

    /// <summary>
    /// <c>manifest</c> jsonb-nin şəkli. Canlı sxemdə <c>capabilities</c> və
    /// <c>installed_by</c> üçün ayrıca sütun yoxdur — hər ikisi burada saxlanılır ki,
    /// məlumat itməsin (oxu tərəfi <see cref="SelectColumns"/>-də eyni açarları çıxarır).
    /// </summary>
    internal static string SerializeManifest(Plugin plugin)
    {
        var caps = plugin.Manifest.Capabilities is null
            ? Array.Empty<string>()
            : System.Linq.Enumerable.ToArray(plugin.Manifest.Capabilities);
        return System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["capabilities"] = caps,
            ["installed_by"] = plugin.InstalledBy.ToString("D"),
        });
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task RemoveAsync(Guid tenantId, Guid pluginId, CancellationToken ct = default) =>
        RemoveAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), pluginId, ct);

    public async Task RemoveAsync(TenantScope tenantScope, Guid pluginId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        // Sükutlu `return` = UI plugin-i siyahıdan silinmiş göstərər, DB-də isə aktiv qalar.
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — plugin silinə bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "DELETE FROM kompasos.plugins WHERE id = @id AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = pluginId;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // Ordinal sıra `SelectColumns` ilə bağlıdır:
    // 0 id · 1 tenant_id · 2 name · 3 version · 4 publisher ·
    // 5 capabilities (manifest-dən, jsonb massivi) · 6 signature · 7 status · 8 package_path ·
    // 9 installed_by (manifest-dən, mətn) · 10 created_at · 11 approved_by · 12 approved_at
    private static Plugin Read(NpgsqlDataReader r)
    {
        var capsRaw = r.IsDBNull(5)
            ? Array.Empty<string>()
            : System.Text.Json.JsonSerializer.Deserialize<string[]>(r.GetString(5)) ?? Array.Empty<string>();
        var manifest = new PluginManifest(
            Name: r.GetString(2),
            Version: r.GetString(3),
            Publisher: r.IsDBNull(4) ? string.Empty : r.GetString(4),
            Capabilities: capsRaw);
        // `installed_by` manifest-dədir; köhnə (manifest-siz) sətirlərdə oxunmaya bilər —
        // belə halda Guid.Empty qalır, çünki domen NOT NULL gözləyir və uydurma id daha pisdir.
        var installedBy = !r.IsDBNull(9) && Guid.TryParse(r.GetString(9), out var parsed)
            ? parsed : Guid.Empty;
        return Plugin.Hydrate(
            pluginId: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            manifest: manifest,
            digest: r.GetString(6),
            status: StatusFromDb(r.GetString(7)),
            packagePath: r.GetString(8),
            installedBy: installedBy,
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

    /// <remarks>
    /// Canlı <c>kompasos.plugin_status</c> enum-unda dörd dəyər var; <c>REJECTED</c>-in
    /// domendə qarşılığı YOXDUR və sükutla <c>Disabled</c>-a çevrilmir — «rədd edilmiş» ilə
    /// «söndürülmüş» fərqli hallardır (birincisi imza/təhlükəsizlik qərarıdır).
    /// </remarks>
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
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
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
