using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using SupabaseClient = Supabase.Client;
using SupabaseOptions = Supabase.SupabaseOptions;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 7 — Tenant DB əlaqəsi. İki rejim:
/// <list type="bullet">
/// <item><b>Postgres birbaşa (Npgsql):</b> <c>KompasConfig.PostgresDsn</c> təyin olunubsa
///   HealthCheck üçün <c>SELECT 1</c>, faktiki sorğular Npgsql üzərindən (Python .env-dəki
///   <c>DATABASE_URL</c> ilə eyni pooler yolu).</item>
/// <item><b>Supabase REST:</b> <c>SupabaseUrl</c>+<c>AnonKey</c> təyin olunubsa storage, RPC,
///   auth — real REST client (CSHARP-2+-də istifadə olunur).</item>
/// </list>
/// URL və açar KODDA HARDCODE DEYİL — <see cref="IConfigManager"/>-dən oxunur.
/// </summary>
public sealed class SupabaseService : ISupabaseService
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseService> _log;
    private SupabaseClient? _restClient;
    private readonly SemaphoreSlim _initGate = new(1, 1);

    public SupabaseService(IConfigManager config, ILogger<SupabaseService> log)
    {
        _config = config;
        _log = log;
    }

    public async Task<HealthCheckResult> HealthCheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var cfg = await _config.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (cfg is null)
            {
                return new HealthCheckResult(false, "Config faylı yoxdur — İlk qurmaqla başla (Onboarding).");
            }

            await _initGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // Yol 1: Postgres birbaşa (üstünlüklü — SPEC-də seçilmiş yol)
                if (!string.IsNullOrWhiteSpace(cfg.PostgresDsn))
                {
                    // Y-20 FIX: əvvəl burada yerli hovuz sahəsi «null-coalescing assignment» ilə
                    // BİR DƏFƏ qurulur, HEÇ VAXT yenidən qurulmurdu. DB switch (Cloud ↔ Private Server)
                    // icra olunduqdan sonra bu sağlamlıq yoxlaması hələ də KÖHNƏ bazaya `SELECT 1`
                    // göndərirdi və operator keçidi uğurlu sanırdı. `ReloadAsync` konfiqurasiyanı
                    // MƏCBURİ yenidən oxuyur: DSN dəyişibsə yeni hovuz qurulur, köhnəsi drain olunur —
                    // yəni yoxlama HƏMİŞƏ hazırda aktiv olan bazaya gedir.
                    var pgSource = await NpgsqlDataSourceProvider.For(_config)
                        .ReloadAsync(cancellationToken).ConfigureAwait(false)
                        ?? throw new InvalidOperationException(
                            "PostgresDsn config-də var, lakin mərkəzi hovuz qurula bilmədi.");
                    await using var conn = await pgSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
                    await using var cmd = new NpgsqlCommand("SELECT 1", conn);
                    var v = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                    _log.LogInformation("Postgres HealthCheck OK (SELECT 1 → {Val})", v);
                    return new HealthCheckResult(true, "Postgres pooler-i canlıdır.");
                }

                // Yol 2: Supabase REST
                if (!string.IsNullOrWhiteSpace(cfg.TenantSupabaseUrl) && !string.IsNullOrWhiteSpace(cfg.TenantSupabaseAnonKey))
                {
                    _restClient ??= new SupabaseClient(cfg.TenantSupabaseUrl!, cfg.TenantSupabaseAnonKey!,
                        new SupabaseOptions { AutoConnectRealtime = false });
                    await _restClient.InitializeAsync().ConfigureAwait(false);
                    _log.LogInformation("Supabase REST HealthCheck OK: {Url}", cfg.TenantSupabaseUrl);
                    return new HealthCheckResult(true, "Supabase REST hazırdır.");
                }

                return new HealthCheckResult(false, "Config faylında nə PostgresDsn, nə də Supabase açarları var.");
            }
            finally
            {
                _initGate.Release();
            }
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "HealthCheck uğursuz");
            // Konkret exception mətni log-a düşür; UI-da yumşaq mesaj (SPEC Faza 6 bərpa ekranı üçün).
            return new HealthCheckResult(false, "Bağlantı yoxdur — Bərpa ekranında yenidən yoxla.");
        }
    }

    // Y-20 FIX: yerli `NormalizeDsn` + `EnsureSslMode` SİLİNDİ. Onlar
    // <see cref="DsnConverter.ToNpgsql"/>-un təkrarı idi və İKİNCİ, müstəqil DSN normallaşdırma
    // yolu yaratmışdılar: eyni config sətri iki fərqli bağlantı sətrinə çevrilə bilərdi, yəni
    // «eyni DSN» müqayisəsi qırılardı və mərkəzi hovuz artıq paylaşılmazdı. İndi bütün proses
    // TƏK çevirici işlədir (o, PENTEST FIX H-1 SSL sərtləşdirməsini də daşıyır).
}
