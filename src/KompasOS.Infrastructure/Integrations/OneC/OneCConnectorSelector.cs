using System;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Integrations.OneC;

/// <summary>
/// FAZA 6 / Y-44 — <c>erp_servers.connector_type</c> dəyərinə görə konnektor seçir.
///
/// <para>
/// <b>Nə dəyişdi:</b> əvvəlki seçici Root parametrindən (<c>one_c_connector_type</c>) oxuyurdu,
/// yəni «bir kirayəçi = bir konnektor» modelini daşıyırdı. Real konfiqurasiya isə
/// SƏTİR-BAŞINADIR: bir şirkətin bir 1C serveri OData ilə, digəri fayl mübadiləsi ilə işləyə
/// bilər. Qlobal seçici həmin ikinci serveri səhv konnektora yönəldərdi və sinxron sükutla
/// boş qayıdardı.
/// </para>
/// </summary>
public sealed class OneCConnectorSelector
{
    private readonly IServiceProvider _sp;
    private readonly ILogger<OneCConnectorSelector> _log;

    public OneCConnectorSelector(IServiceProvider sp, ILogger<OneCConnectorSelector> log)
    {
        _sp = sp ?? throw new ArgumentNullException(nameof(sp));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>
    /// Serverin öz tipinə uyğun konnektor. Naməlum/boş tip üçün <c>null</c> qaytarılır və
    /// SƏBƏB loglanır — sükutlu <c>null</c> «sinxron işlədi, satış yoxdur» kimi oxunardı.
    /// </summary>
    public IOneCConnector? For(string? connectorType, string serverName)
    {
        switch (connectorType?.Trim().ToLowerInvariant())
        {
            case "http":
            case "odata":
                return (IOneCConnector)_sp.GetService(typeof(HttpOneCConnector))!;
            case "com":
                return (IOneCConnector)_sp.GetService(typeof(ComOneCConnector))!;
            case "file":
                return (IOneCConnector)_sp.GetService(typeof(FileExchangeConnector))!;
            case null:
            case "":
                _log.LogWarning(
                    "ONEC_CONNECTOR_NOT_CONFIGURED server={Server} — `connector_type` boşdur, " +
                    "sinxronizasiya işə düşməyəcək.", serverName);
                return null;
            case "none":
                _log.LogInformation("ONEC_CONNECTOR_DISABLED server={Server}", serverName);
                return null;
            default:
                _log.LogWarning(
                    "ONEC_CONNECTOR_UNKNOWN_TYPE server={Server} value={Value} — gözlənilən: Http/Com/File.",
                    serverName, connectorType);
                return null;
        }
    }
}
