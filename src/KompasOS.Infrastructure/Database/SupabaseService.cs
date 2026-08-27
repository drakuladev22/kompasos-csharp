using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using SupabaseClient = Supabase.Client;
using SupabaseOptions = Supabase.SupabaseOptions;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 7 — Tenant Supabase əlaqəsi. URL və anon açar
/// <see cref="IConfigManager"/>-dən (yəni <c>kompasos.config</c> AES-256-GCM ilə) oxunur.
/// KODDA HARDCODE YOX.
/// </summary>
public sealed class SupabaseService : ISupabaseService
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseService> _log;
    private SupabaseClient? _client;
    private readonly SemaphoreSlim _initGate = new(1, 1);

    public SupabaseService(IConfigManager config, ILogger<SupabaseService> log)
    {
        _config = config;
        _log = log;
    }

    private async Task<SupabaseClient?> GetClientAsync(CancellationToken cancellationToken)
    {
        if (_client is not null) return _client;
        await _initGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_client is not null) return _client;
            var cfg = await _config.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (cfg is null)
            {
                _log.LogWarning("kompasos.config tapılmadı: {Path}", _config.ConfigFilePath);
                return null;
            }

            var options = new SupabaseOptions { AutoConnectRealtime = false };
            _client = new SupabaseClient(cfg.TenantSupabaseUrl, cfg.TenantSupabaseAnonKey, options);
            await _client.InitializeAsync().ConfigureAwait(false);
            _log.LogInformation("Supabase tenant klienti hazırdır: {Url}", cfg.TenantSupabaseUrl);
            return _client;
        }
        finally
        {
            _initGate.Release();
        }
    }

    public async Task<HealthCheckResult> HealthCheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var client = await GetClientAsync(cancellationToken).ConfigureAwait(false);
            if (client is null)
            {
                return new HealthCheckResult(false, "Config faylı yoxdur — İlk qurmaqla başla (Onboarding).");
            }
            // Yüngül probe: auth session — real cədvəl yoxlaması CSHARP-2-də əlavə olunur.
            _ = client.Auth.CurrentSession;
            return new HealthCheckResult(true, null);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Supabase HealthCheck uğursuz oldu");
            // Bilərəkdən konkret exception mətni burada saxlanılır (log-a düşür),
            // istifadəçiyə göstərilən mesaj daha yumşaqdır — SPEC Faza 6 bərpa ekranı üçün.
            return new HealthCheckResult(false, "Bağlantı yoxdur — Bərpa ekranında yenidən yoxla.");
        }
    }
}
