using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Shifts;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// #35 — <see cref="IFeatureModuleToggles"/>-un Postgres implementasiyası.
///
/// <para>
/// <b>Nə sınmışdı:</b> istehsalat konteynerində <c>InMemoryFeatureModuleToggles</c>
/// qeydiyyatdan keçmişdi — vəziyyət <c>ConcurrentDictionary</c>-də saxlanılırdı və
/// <b>proses bağlananda İTİRDİ</b>. Üstəlik onu dolduran <c>Set(...)</c> metodunu heç kim
/// çağırmırdı, yəni lüğət HƏMİŞƏ boş qalırdı: hər modul «açıq» görünürdü. Yəni admin
/// <c>kompasos.feature_toggles</c> cədvəlində modulu söndürsə də, proqram onu açıq sayırdı.
/// </para>
///
/// <para>
/// <b>FAIL-OPEN QƏSDƏNdir və DƏYİŞMƏYİB:</b> sətir yoxdursa, cədvəl yoxdursa və ya oxu
/// alınmasa modul AÇIQ sayılır. Səbəb: modulu söndürmək QƏSDLİ admin qərarıdır —
/// konfiqurasiya boşluğu və ya şəbəkə nasazlığı işçinin növbə dəyişmə sorğusu göndərməsini
/// dayandırmamalıdır. Fail-closed seçsəydik, bir DB kəsintisi bütün modulları söndürərdi.
/// </para>
///
/// <para>
/// <b>Niyə keş var:</b> toggle hər sorğu axınında yoxlanılır (məs. hər növbə dəyişmə
/// təqdimində). Hər dəfə DB-yə getmək gündəlik axına əlavə round-trip qoyardı. Keş
/// <see cref="CacheTtl"/> müddətindən sonra köhnəlir — admin söndürməsi ən çox bu qədər
/// gecikir və bu, qəbul edilən mübadilədir (söndürmə təcili əməliyyat deyil).
/// </para>
/// </summary>
public sealed class SupabaseFeatureModuleToggles : IFeatureModuleToggles
{
    /// <summary>
    /// Keşin ömrü. <b>Root parametri DEYİL</b>: bu, tətbiqin daxili oxu-strategiyasıdır və
    /// Root-a verilsəydi «toggle niyə gec işləyir?» sualı iki fərqli parametrə bölünərdi.
    /// </summary>
    public static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(2);

    internal const string SelectSql =
        @"SELECT is_enabled
            FROM kompasos.feature_toggles
           WHERE tenant_id = @tenantId AND module_key = @moduleKey";

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseFeatureModuleToggles> _log;

    private readonly ConcurrentDictionary<(Guid Tenant, string Module), (bool Enabled, DateTimeOffset ReadAt)>
        _cache = new();

    public SupabaseFeatureModuleToggles(IConfigManager config, ILogger<SupabaseFeatureModuleToggles> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<bool> IsEnabledAsync(
        TenantScope tenantScope, string moduleKey, CancellationToken ct = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        if (string.IsNullOrWhiteSpace(moduleKey)) return true;

        // Root (cross-tenant) sessiyada modul sətri yoxdur — toggle tenant-a bağlıdır.
        if (tenantScope.IsRoot) return true;

        var key = (tenantScope.TenantId, moduleKey.Trim());
        if (_cache.TryGetValue(key, out var cached) &&
            DateTimeOffset.UtcNow - cached.ReadAt < CacheTtl)
        {
            return cached.Enabled;
        }

        var enabled = await ReadAsync(tenantScope, key.Item2, ct).ConfigureAwait(false);
        _cache[key] = (enabled, DateTimeOffset.UtcNow);
        return enabled;
    }

    private async Task<bool> ReadAsync(TenantScope scope, string moduleKey, CancellationToken ct)
    {
        try
        {
            var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
            if (src is null)
            {
                // Konfiqurasiya yoxdursa fail-open — lakin SƏSSİZ deyil: admin toggle-ın niyə
                // işləmədiyini jurnaldan tapa bilməlidir.
                _log.LogDebug("FEATURE_TOGGLE_NO_DSN module={Module} — açıq sayılır.", moduleKey);
                return true;
            }

            await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(SelectSql, session.Connection);
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = scope.TenantId;
            cmd.Parameters.Add("@moduleKey", NpgsqlDbType.Text).Value = moduleKey;

            var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);

            // Sətir yoxdursa modul AÇIQdır — söndürmə açıq qərardır, sətrin olmaması yox.
            return value is not bool b || b;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Fail-open: bir DB kəsintisi bütün modulları söndürməməlidir (bax sinif başlığı).
            _log.LogWarning(ex, "FEATURE_TOGGLE_READ_FAILED module={Module} — açıq sayılır.", moduleKey);
            return true;
        }
    }
}
