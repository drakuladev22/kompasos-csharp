using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Integrations.OneC;

/// <summary>SPEC Faza 7 — 1C HTTP/OData connector.</summary>
public sealed class HttpOneCConnector : IOneCConnector
{
    private readonly ILogger<HttpOneCConnector> _log;
    public HttpOneCConnector(ILogger<HttpOneCConnector> log) => _log = log;
    public string TypeCode => "Http";
    public Task SyncSalesPointsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        _log.LogInformation("1C HTTP sinxron başladı: tenant={Tenant}", tenantId);
        // Real impl sonrakı iterasiyada: HttpClient + OData sorğuları.
        return Task.CompletedTask;
    }
}

/// <summary>SPEC Faza 7 — 1C COM (yalnız Windows) connector.</summary>
public sealed class ComOneCConnector : IOneCConnector
{
    private readonly ILogger<ComOneCConnector> _log;
    public ComOneCConnector(ILogger<ComOneCConnector> log) => _log = log;
    public string TypeCode => "Com";
    public Task SyncSalesPointsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        _log.LogInformation("1C COM sinxron başladı: tenant={Tenant}", tenantId);
        return Task.CompletedTask;
    }
}

/// <summary>SPEC Faza 7 — 1C fayl mübadiləsi (CSV/XML export/import).</summary>
public sealed class FileExchangeConnector : IOneCConnector
{
    private readonly ILogger<FileExchangeConnector> _log;
    public FileExchangeConnector(ILogger<FileExchangeConnector> log) => _log = log;
    public string TypeCode => "File";
    public Task SyncSalesPointsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        _log.LogInformation("1C File sinxron başladı: tenant={Tenant}", tenantId);
        return Task.CompletedTask;
    }
}

/// <summary>
/// ROOT parametrindən oxunan tipi əsas götürərək düzgün connector-u qaytarır.
///
/// <para>
/// <b>Açarın CANLI mənbəyi (Y-43 araşdırması):</b> <see cref="ConnectorTypeKey"/> —
/// <c>one_c_connector_type</c> — <c>SystemLimitKey</c> enum-unda YOXDUR (o enum Python
/// <c>policies.py</c>-dən köçürülüb), lakin <c>RootControlParameter.All</c> kataloqunda
/// MÖVCUDDUR (Enum tipli, defolt <c>"None"</c>). Root Panel dəyəri məhz bu kiçik hərfli açarla
/// <c>kompasos.system_limits</c>-ə yazır, yəni açarı BÖYÜK hərfə çevirmək sətri tapılmaz
/// edərdi. Açar «ölü» deyil — sadəcə Root heç vaxt təyin etməyibsə sətir də olmur.
/// </para>
///
/// <para>
/// <b>Per-tenant oxu:</b> əvvəl <c>TenantScope.Root</c> ilə oxunurdu; <c>system_limits</c>-in
/// PK-si <c>(tenant_id, limit_key)</c> olduğuna görə Root oxusu <c>LIMIT 1</c> ilə TƏSADÜFİ
/// bir şirkətin dəyərini götürürdü. İndi aktiv sessiyanın tenant-i tələb olunur.
/// </para>
///
/// <para>
/// <b>Qeyd — bu seçici QLOBAL, çox-serverli dizayn isə SƏTİR-BAŞINA-dır:</b> real
/// konfiqurasiya <c>kompasos.erp_servers.connector_type</c> sütunundadır (bax
/// <c>ErpConnectionTester</c>, <c>ErpServer.ConnectorType</c>). Bu seçici köhnə «bir tenant =
/// bir konnektor» modelini daşıyır və sinxronizasiya axını <c>erp_servers</c>-ə keçəndə
/// silinməlidir.
/// </para>
/// </summary>
public sealed class OneCConnectorSelector
{
    /// <summary>Root Panel kataloqundakı yazılışla EYNİ olmalıdır (bax sinif şərhi).</summary>
    public const string ConnectorTypeKey = "one_c_connector_type";

    private readonly IServiceProvider _sp;
    private readonly IRootControlService _root;
    private readonly IAmbientTenantContext _ambient;
    private readonly ILogger<OneCConnectorSelector> _log;

    public OneCConnectorSelector(
        IServiceProvider sp,
        IRootControlService root,
        IAmbientTenantContext ambient,
        ILogger<OneCConnectorSelector> log)
    {
        _sp = sp;
        _root = root;
        _ambient = ambient;
        _log = log;
    }

    public async Task<IOneCConnector?> SelectAsync(CancellationToken cancellationToken = default)
    {
        var tenant = _ambient.Current;
        if (tenant is null)
        {
            _log.LogWarning("ONEC_CONNECTOR_NO_TENANT — {Reason}", _ambient.UnavailableReasonAz);
            return null;
        }

        var type = await _root.GetAsync(tenant.Scope, ConnectorTypeKey, cancellationToken).ConfigureAwait(false);
        switch (type?.Trim().ToLowerInvariant())
        {
            case "http": return (IOneCConnector)_sp.GetService(typeof(HttpOneCConnector))!;
            case "com": return (IOneCConnector)_sp.GetService(typeof(ComOneCConnector))!;
            case "file": return (IOneCConnector)_sp.GetService(typeof(FileExchangeConnector))!;
            case null:
            case "":
                // ƏVVƏLKİ QÜSUR: `_ => null` — «Root heç nə seçməyib» ilə «açar tapılmadı»
                // eyni sükutlu nəticəni verirdi.
                _log.LogWarning(
                    "ONEC_CONNECTOR_NOT_CONFIGURED tenant={Tenant} key={Key} — Root paneldə " +
                    "«1C connector tipi» seçilməyib, sinxronizasiya işə düşməyəcək.",
                    tenant.TenantId, ConnectorTypeKey);
                return null;
            case "none":
                _log.LogInformation(
                    "ONEC_CONNECTOR_DISABLED tenant={Tenant} — tip «None» seçilib.", tenant.TenantId);
                return null;
            default:
                _log.LogWarning(
                    "ONEC_CONNECTOR_UNKNOWN_TYPE tenant={Tenant} value={Value} — gözlənilən: None/Http/Com/File.",
                    tenant.TenantId, type);
                return null;
        }
    }
}
