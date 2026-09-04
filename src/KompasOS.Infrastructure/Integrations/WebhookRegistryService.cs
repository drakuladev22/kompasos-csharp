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
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Integrations;

/// <summary>
/// SPEC V2 — webhook_endpoints cədvəlindən oxu + HttpClient POST + per-minute rate-limit.
/// Sürət-limiti in-memory sliding window ilə tətbiq olunur (basit, tenant-tərəfli).
///
/// <para>
/// <b>FAZA 6 / C-04 — SXEM SÜRÜŞMƏSİ DÜZƏLDİLDİ.</b> Sorğu <c>url</c> və
/// <c>max_per_minute</c> sütunlarını oxuyurdu; canlı <c>kompasos.webhook_endpoints</c>-də
/// URL sütununun adı <c>target_url</c>-dir, <c>max_per_minute</c> isə ÜMUMİYYƏTLƏ YOXDUR.
/// Nəticə: hər <c>DispatchAsync</c> <c>42703</c> ilə düşürdü — yəni webhook inteqrasiyası
/// heç vaxt işləməmişdi.
/// </para>
/// <para>
/// <b>Sürət limiti niyə sabitdir.</b> Nə cədvəldə sütun, nə də <c>system_limits</c>-də
/// (231 açar yoxlanıldı) uyğun açar var. Limiti tamamilə söndürmək ən pis seçimdir —
/// yanlış konfiqurasiya olunmuş endpoint dəqiqədə minlərlə POST alardı. Ona görə
/// <see cref="DefaultMaxPerMinute"/> tətbiq olunur və bu, sabit kimi AÇIQ elan edilir;
/// per-endpoint limit üçün sxemə sütun (və ya <c>system_limits</c> açarı) lazımdır.
/// </para>
/// <para>
/// <b>Tenant izolyasiyası.</b> Əvvəl <c>OpenConnectionAsync</c> işlədilirdi — RLS GUC-ları
/// qurulmurdu və sorğuda <c>tenant_id</c> filtri də yox idi, yəni BİR tenant-in hadisəsi
/// BAŞQA tenant-in endpoint-inə göndərilə bilərdi. İndi <c>OpenScopedAsync</c> ilə scope
/// qurulur və SQL-də sərt filtr var. Aktiv sessiya yoxdursa (<see cref="IAmbientTenantContext"/>
/// <c>null</c> qaytarır) dispatch SÜKUTLA Root-a düşmür — boş siyahı qaytarılır və səbəb
/// loglanır.
/// </para>
/// </summary>
public sealed class WebhookRegistryService : IWebhookRegistry
{
    /// <summary>
    /// Endpoint başına dəqiqəlik POST həddi. Canlı sxemdə per-endpoint sütun olmadığı üçün
    /// tətbiq səviyyəsində sabitdir (bax sinif şərhi).
    /// </summary>
    public const int DefaultMaxPerMinute = 60;

    /// <summary>Oxu sorğusu — cədvəl/sütun adları canlı sxemə kilidlənib (test yoxlayır).</summary>
    public const string ListSql = @"
        SELECT id, event_type, target_url, is_active
          FROM kompasos.webhook_endpoints
         WHERE event_type = @e AND is_active = TRUE AND tenant_id = @t
         ORDER BY created_at";

    private readonly IConfigManager _config;
    private readonly IAuditLog _audit;
    private readonly HttpClient _http;
    private readonly IAmbientTenantContext _ambient;
    private readonly ILogger<WebhookRegistryService> _log;
    private readonly ConcurrentDictionary<Guid, RateWindow> _windows = new();

    public WebhookRegistryService(
        IConfigManager config,
        IAuditLog audit,
        HttpClient http,
        IAmbientTenantContext ambient,
        ILogger<WebhookRegistryService> log)
    {
        _config = config;
        _audit = audit;
        _http = http;
        _ambient = ambient;
        _log = log;
    }

    public async Task<IReadOnlyList<WebhookEndpoint>> ListAsync(string eventType, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return Array.Empty<WebhookEndpoint>();

        // Tenant olmadan endpoint siyahısı oxunmur — cross-tenant sızma qapısıdır.
        // Səbəb loglanır ki, «heç bir webhook yoxdur» ilə «sessiya tenant-siz idi» qarışmasın.
        var tenant = _ambient.Current;
        if (tenant is null)
        {
            _log.LogWarning("WEBHOOK_LIST_NO_TENANT event={Event} — {Reason}", eventType, _ambient.UnavailableReasonAz);
            return Array.Empty<WebhookEndpoint>();
        }

        var list = new List<WebhookEndpoint>();
        await using var session = await src.OpenScopedAsync(tenant.Scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(ListSql, session.Connection);
        cmd.Parameters.Add("@e", NpgsqlTypes.NpgsqlDbType.Text).Value = eventType;
        cmd.Parameters.Add("@t", NpgsqlTypes.NpgsqlDbType.Uuid).Value = tenant.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new WebhookEndpoint(
                r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), DefaultMaxPerMinute));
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
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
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
