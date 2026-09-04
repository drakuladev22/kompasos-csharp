using System;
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
/// FAZA 6 / Y-42 — <c>kompasos.app_versions</c> üzərində <see cref="IUpdateManifestStore"/>.
///
/// <para>
/// <b>Nə sınmışdı:</b> portun yeganə implementasiyası <c>InMemoryUpdateManifestStore</c> idi
/// və o, HƏMİŞƏ <c>null</c> qaytarırdı — yəni avtomatik yeniləmə mexanizmi tam yazılmış
/// olsa da (imza yoxlaması, SHA-256, endirmə, quraşdırma) HEÇ VAXT bir yenilik görmürdü.
/// Cədvəllər (<c>app_versions</c>, <c>app_version_tenant_targets</c>) canlı sxemdə
/// MÖVCUD və istifadəsiz idi.
/// </para>
///
/// <para>
/// <b>İKİ MƏNBƏ, SIRA VACİBDİR:</b>
/// <list type="number">
/// <item><c>app_version_tenant_targets</c> — kirayəçiyə TƏYİN EDİLMİŞ versiya. Varsa, ƏN
///       ÜSTÜNDÜR: vendor konkret müştərini konkret versiyada saxlaya bilər (canary,
///       geri qaytarma, uyğunluq problemi). Onu «ən son»la əvəz etsək, vendorun qərarı
///       sükutla ləğv olunardı.</item>
/// <item>Ümumi kanal — təyinat yoxdursa <c>stable</c> kanalının ən son PUBLISH olunmuş
///       versiyası.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Yalnız DAHA YENİ versiya qaytarılır.</b> Müqayisə <see cref="Version"/> ilədir,
/// mətn müqayisəsi ilə YOX: <c>"1.10.0" &lt; "1.9.0"</c> mətn olaraq doğrudur və proqram
/// istifadəçini geriyə «yeniləyərdi».
/// </para>
///
/// <para>
/// <b>Bu port TENANT cədvəllərində deyil, VENDOR məlumatındadır</b> — lakin fiziki olaraq
/// tenant bazasındakı <c>kompasos.app_versions</c>-da yaşayır (vendor onu replikasiya edir).
/// Ona görə oxu tenant scope ilə açılır; <c>app_versions</c>-da <c>tenant_id</c> YOXDUR,
/// yəni sətirlər bütün kirayəçilər üçün ortaqdır — filtr yalnız hədəf cədvəlində var.
/// </para>
/// </summary>
public sealed class SupabaseUpdateManifestStore : TenantScopedRepositoryBase, IUpdateManifestStore
{
    /// <summary>Təyinat yoxdursa oxunan kanal.</summary>
    public const string DefaultChannel = "stable";

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseUpdateManifestStore> _log;

    public SupabaseUpdateManifestStore(IConfigManager config, ILogger<SupabaseUpdateManifestStore> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>Kirayəçiyə TƏYİN EDİLMİŞ versiya (varsa) — kanal filtri TƏTBİQ EDİLMİR.</summary>
    public const string SelectPinnedSql = @"
        SELECT v.version_number, v.storage_path, v.sha256_hash, v.published_at, v.created_at
          FROM kompasos.app_version_tenant_targets t
          JOIN kompasos.app_versions v ON v.id = t.target_version_id
         WHERE t.tenant_id = @tenantId
         ORDER BY t.set_at DESC
         LIMIT 1";

    /// <summary>
    /// Kanalın ən son PUBLISH olunmuş versiyası.
    /// <c>published_at IS NOT NULL</c> — hazırlanmış, lakin dərc edilməmiş sətir
    /// istifadəçiyə getməməlidir (o, hələ imzalanmamış ola bilər).
    /// </summary>
    public const string SelectLatestSql = @"
        SELECT version_number, storage_path, sha256_hash, published_at, created_at
          FROM kompasos.app_versions
         WHERE channel = @channel AND published_at IS NOT NULL
         ORDER BY published_at DESC
         LIMIT 1";

    public async Task<UpdateManifest?> GetLatestForTenantAsync(
        Guid tenantId, string currentVersion, CancellationToken cancellationToken = default)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;

        var scope = TenantScope.Create(tenantId);
        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);

        var manifest =
            await ReadPinnedAsync(session.Connection, tenantId, cancellationToken).ConfigureAwait(false)
            ?? await ReadLatestAsync(session.Connection, cancellationToken).ConfigureAwait(false);

        if (manifest is null) return null;

        if (!IsNewer(manifest.Version, currentVersion))
        {
            _log.LogDebug("UPDATE_NOT_NEWER candidate={Candidate} current={Current}",
                manifest.Version, currentVersion);
            return null;
        }

        return manifest;
    }

    private async Task<UpdateManifest?> ReadPinnedAsync(
        NpgsqlConnection conn, Guid tenantId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(SelectPinnedSql, conn);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        return await ReadOneAsync(cmd, ct).ConfigureAwait(false);
    }

    private async Task<UpdateManifest?> ReadLatestAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(SelectLatestSql, conn);
        cmd.Parameters.Add("@channel", NpgsqlDbType.Text).Value = DefaultChannel;
        return await ReadOneAsync(cmd, ct).ConfigureAwait(false);
    }

    private async Task<UpdateManifest?> ReadOneAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;

        var version = r.GetString(0);
        var storagePath = r.GetString(1);
        var sha256 = r.GetString(2);
        var publishedAt = r.IsDBNull(3)
            ? r.GetFieldValue<DateTimeOffset>(4)     // dərc edilməmiş təyinat — yaradılma anı
            : r.GetFieldValue<DateTimeOffset>(3);

        if (!Uri.TryCreate(storagePath, UriKind.Absolute, out var url))
        {
            // Sükutla NULL qaytarmırıq: səhv URL «yenilik yoxdur» kimi görünsəydi, bütün
            // parkın yenilənməməsi ay-larla fərq edilməzdi.
            _log.LogError("UPDATE_MANIFEST_BAD_URL version={Version} path={Path}", version, storagePath);
            throw new InvalidOperationException(
                $"app_versions.storage_path mütləq URL deyil (version={version}): «{storagePath}».");
        }

        return new UpdateManifest(version, url, sha256, publishedAt);
    }

    /// <summary>
    /// Semantik müqayisə. <b>Mətn müqayisəsi QƏSDƏN İSTİFADƏ EDİLMİR:</b> mətn olaraq
    /// <c>"1.10.0" &lt; "1.9.0"</c> doğrudur, yəni proqram istifadəçini GERİYƏ yeniləyərdi.
    /// <para>
    /// Parse alınmasa <c>false</c> — «əmin deyiliksə yeniləmə etmirik». Yanlış formatlı
    /// versiya ilə yeniləmə başlatmaq imzalanmamış paketi endirmək riskini artırardı.
    /// </para>
    /// </summary>
    internal static bool IsNewer(string candidate, string current)
    {
        if (!Version.TryParse(Normalize(candidate), out var candidateVersion)) return false;
        if (!Version.TryParse(Normalize(current), out var currentVersion)) return false;
        return candidateVersion > currentVersion;
    }

    /// <summary>«v1.2.3» / «1.2.3-beta» kimi formaları <see cref="Version"/>-ə uyğunlaşdırır.</summary>
    private static string Normalize(string raw)
    {
        var value = (raw ?? string.Empty).Trim();
        if (value.StartsWith("v", StringComparison.OrdinalIgnoreCase)) value = value[1..];
        var dash = value.IndexOf('-');
        if (dash > 0) value = value[..dash];
        return value;
    }
}
