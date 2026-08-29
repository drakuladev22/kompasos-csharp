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
/// </summary>
public sealed class OneCConnectorSelector
{
    private readonly IServiceProvider _sp;
    private readonly IRootControlService _root;

    public OneCConnectorSelector(IServiceProvider sp, IRootControlService root)
    {
        _sp = sp;
        _root = root;
    }

    public async Task<IOneCConnector?> SelectAsync(CancellationToken cancellationToken = default)
    {
        var type = await _root.GetAsync(KompasOS.Core.Domain.Auth.TenantScope.Root, "one_c_connector_type", cancellationToken).ConfigureAwait(false);
        return type?.ToLowerInvariant() switch
        {
            "http" => (IOneCConnector)_sp.GetService(typeof(HttpOneCConnector))!,
            "com" => (IOneCConnector)_sp.GetService(typeof(ComOneCConnector))!,
            "file" => (IOneCConnector)_sp.GetService(typeof(FileExchangeConnector))!,
            _ => null // None
        };
    }
}
