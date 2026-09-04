using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Integrations.OneC;

// ═══════════════════════════════════════════════════════════════════════════
// FAZA 6 / Y-44 — SÜKUTLU «UĞUR» YOLU BAĞLANDI
// ───────────────────────────────────────────────────────────────────────────
// NƏ SINMIŞDI: üç konnektorun `SyncSalesPointsAsync`-i bir INFO log yazıb
// `Task.CompletedTask` qaytarırdı — yəni «1C sinxron başladı» yazılır, HEÇ NƏ
// baş vermir və çağıran UĞUR alırdı. Hazırda çağıran yoxdur, lakin ilk çağıran
// əlavə olunan gün sistem satışların gəldiyinə İNANARDI: xal hesablanmaz, satış
// icmalı boş qalar və heç bir xəta görünməzdi.
//
// NİYƏ TAM İMPLEMENTASİYA BU DƏYİŞİKLİKDƏ DEYİL: Python etalonu
// (`infrastructure/erp/one_c_connector.py` + `erp/sales.py`) tək metod deyil, AYRICA
// ALT-SİSTEMDİR — `OneCServerConfig` (deşifrə olunmuş bağlantı), `fetch_sales`
// (kursor + səhifələmə + 429/5xx retry), `SalesTransactionRepository` (idempotent
// yazma), `PostgresMatchDirectory` (mağaza/satıcı uyğunlaşdırması, ad oxşarlığı) və
// «Şübhəli Satışlar» növbəsi. Üstəlik cari port imzası (`SyncSalesPointsAsync(tenantId)`)
// həmin dizayna UYĞUN DEYİL: Python modeli SERVER-başınadır və kursor daşıyır,
// bu isə tenant-başınadır və vəziyyətsizdir. Uydurma implementasiya yazmaq səhv
// data modelini kodda bərkidərdi.
//
// ONA GÖRƏ: metodlar UCADAN dayanır. Bu, funksiyanı «yox» etmir — o, onsuz da yox
// idi; sadəcə yoxluğu GÖRÜNƏN edir. Eyni naxış layihədə mövcud olmayan cədvəllər
// üçün də tətbiq olunub (`NotSupportedException` + səbəb).
//
// TAMAMLAMAQ ÜÇÜN LAZIM OLANLAR (migration-architect üçün):
//   1. Portun `erp_servers` sətrinə (server_id + kursor) köçürülməsi;
//   2. OData sənəd/sahə müqaviləsi (hansı sənəd, hansı sahələr);
//   3. `sales_transactions` idempotent yazma + uyğunlaşdırma qaydaları.
// ═══════════════════════════════════════════════════════════════════════════

/// <summary>SPEC Faza 7 — 1C HTTP/OData connector. Y-44: sinxron hələ portlanmayıb.</summary>
public sealed class HttpOneCConnector : IOneCConnector
{
    private readonly ILogger<HttpOneCConnector> _log;
    public HttpOneCConnector(ILogger<HttpOneCConnector> log) => _log = log;
    public string TypeCode => "Http";

    public Task SyncSalesPointsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        _log.LogError("ONEC_SYNC_NOT_IMPLEMENTED type={Type} tenant={Tenant}", TypeCode, tenantId);
        throw new NotSupportedException(OneCSyncNotPorted.Message("HTTP/OData"));
    }
}

/// <summary>SPEC Faza 7 — 1C COM (yalnız Windows) connector. Y-44: sinxron hələ portlanmayıb.</summary>
public sealed class ComOneCConnector : IOneCConnector
{
    private readonly ILogger<ComOneCConnector> _log;
    public ComOneCConnector(ILogger<ComOneCConnector> log) => _log = log;
    public string TypeCode => "Com";

    public Task SyncSalesPointsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        _log.LogError("ONEC_SYNC_NOT_IMPLEMENTED type={Type} tenant={Tenant}", TypeCode, tenantId);
        throw new NotSupportedException(OneCSyncNotPorted.Message("COM (V83.COMConnector)"));
    }
}

/// <summary>SPEC Faza 7 — 1C fayl mübadiləsi. Y-44: sinxron hələ portlanmayıb.</summary>
public sealed class FileExchangeConnector : IOneCConnector
{
    private readonly ILogger<FileExchangeConnector> _log;
    public FileExchangeConnector(ILogger<FileExchangeConnector> log) => _log = log;
    public string TypeCode => "File";

    public Task SyncSalesPointsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        _log.LogError("ONEC_SYNC_NOT_IMPLEMENTED type={Type} tenant={Tenant}", TypeCode, tenantId);
        throw new NotSupportedException(OneCSyncNotPorted.Message("Fayl mübadiləsi (CSV/XML)"));
    }
}

/// <summary>Y-44 — üç konnektorun ORTAQ, aydın xəta mətni.</summary>
internal static class OneCSyncNotPorted
{
    public static string Message(string channel) =>
        $"1C satış sinxronizasiyası ({channel}) hələ C#-a köçürülməyib. "
        + "Bağlantı TESTİ işləyir (ErpConnectionTester), lakin satış sənədlərinin "
        + "gətirilməsi — kursor, səhifələmə, idempotent yazma və satıcı uyğunlaşdırması — "
        + "ayrıca alt-sistemdir. Bu metod SÜKUTLA uğur qaytarmır ki, sistem satışların "
        + "gəldiyinə yanlış inanmasın.";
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
