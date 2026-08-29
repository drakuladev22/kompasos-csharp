using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Integrations;

/// <summary>
/// SPEC V2 — webhook_endpoints cədvəlindən oxu + HttpClient POST + per-minute rate-limit.
/// Sürət-limiti in-memory sliding window ilə tətbiq olunur (basit, tenant-tərəfli).
/// </summary>
public sealed class WebhookRegistryService : IWebhookRegistry
{
    private readonly IConfigManager _config;
    private readonly IAuditLog _audit;
    private readonly HttpClient _http;
    private readonly ILogger<WebhookRegistryService> _log;
    private readonly ConcurrentDictionary<Guid, RateWindow> _windows = new();
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public WebhookRegistryService(IConfigManager config, IAuditLog audit, HttpClient http, ILogger<WebhookRegistryService> log)
    {
        _config = config;
        _audit = audit;
        _http = http;
        _log = log;
    }

    public async Task<IReadOnlyList<WebhookEndpoint>> ListAsync(string eventType, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return Array.Empty<WebhookEndpoint>();
        var list = new List<WebhookEndpoint>();
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "SELECT id, event_type, url, is_active, max_per_minute FROM kompasos.webhook_endpoints WHERE event_type = @e AND is_active = TRUE", conn);
        cmd.Parameters.AddWithValue("@e", eventType);
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new WebhookEndpoint(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetInt32(4)));
        }
        return list;
    }

    public async Task DispatchAsync(string eventType, object payload, CancellationToken cancellationToken = default)
    {
        var endpoints = await ListAsync(eventType, cancellationToken).ConfigureAwait(false);
        var json = JsonSerializer.Serialize(payload);
        foreach (var ep in endpoints)
        {
            if (!AllowThrough(ep.Id, ep.MaxPerMinute))
            {
                _log.LogWarning("Webhook rate-limit aşıldı: {Url}", ep.Url);
                continue;
            }
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, ep.Url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
                using var response = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    await _audit.WriteAsync($"webhook.dispatched:{eventType}:{ep.Url}", null, TenantScope.Root, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // 4xx/5xx uğur DEYİL — ayrıca audit hadisəsi. "dispatched"-i uğur mənasında istifadə edirik.
                    await _audit.WriteAsync($"webhook.dispatch_failed:{eventType}:{ep.Url}:HTTP {(int)response.StatusCode}", null, TenantScope.Root, cancellationToken).ConfigureAwait(false);
                    _log.LogWarning("Webhook status {Status}: {Url}", (int)response.StatusCode, ep.Url);
                }
            }
            // NIYƏ AYRICA OCE QOLU: ümumi catch OCE-ni də udurdu — istifadəçi/host cancel etsə də
            // növbəti endpoint-ə keçilirdi. Cancel siqnalını hörmətlə saxlayırıq: kooperativ ləğv,
            // batch-in dayanmasını tələb edir. Yalnız CT-nin özü ləğv edildikdə çıxırıq ki, endpoint-in
            // öz timeout-u ilə yaranan OCE (məs. HttpClient timeout) hələ də "uğursuzluq" kimi audit olunsun.
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Webhook dispatch uğursuz: {Url}", ep.Url);
                try { await _audit.WriteAsync($"webhook.dispatch_error:{eventType}:{ep.Url}:{ex.GetType().Name}", null, TenantScope.Root, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch { /* audit-in özü uğursuzsa əsas exception-ı basma */ }
            }
        }
    }

    private bool AllowThrough(Guid endpointId, int maxPerMinute)
    {
        var w = _windows.GetOrAdd(endpointId, _ => new RateWindow());
        return w.TryConsume(maxPerMinute);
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
            _source = NpgsqlDataSource.Create(Database.DsnConverter.ToNpgsql(cfg.PostgresDsn!));
            return _source;
        }
        finally { _gate.Release(); }
    }

    private sealed class RateWindow
    {
        private readonly Queue<DateTime> _hits = new();
        private readonly object _lock = new();
        public bool TryConsume(int maxPerMinute)
        {
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                while (_hits.Count > 0 && now - _hits.Peek() > TimeSpan.FromMinutes(1)) _hits.Dequeue();
                if (_hits.Count >= maxPerMinute) return false;
                _hits.Enqueue(now);
                return true;
            }
        }
    }
}
