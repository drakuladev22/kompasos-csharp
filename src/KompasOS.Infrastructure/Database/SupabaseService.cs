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
    private NpgsqlDataSource? _pgSource;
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
                    _pgSource ??= NpgsqlDataSource.Create(NormalizeDsn(cfg.PostgresDsn));
                    await using var conn = await _pgSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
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

    /// <summary>
    /// URI formatını (<c>postgresql://user:pw@host:port/db?query</c>) Npgsql-in key=value
    /// bağlantı sətrinə çevirir. Npgsql URI-ni birbaşa qəbul etmir.
    /// </summary>
    private static string NormalizeDsn(string dsn)
    {
        if (!dsn.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !dsn.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            // Onsuz da Npgsql-uyğun key=value formatındadır.
            return EnsureSslMode(dsn);
        }

        var uri = new Uri(dsn);
        var b = new Npgsql.NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Database = uri.AbsolutePath.TrimStart('/'),
            SslMode = Npgsql.SslMode.Require,
        };
        var userInfo = uri.UserInfo;
        if (!string.IsNullOrEmpty(userInfo))
        {
            var parts = userInfo.Split(':', 2);
            b.Username = Uri.UnescapeDataString(parts[0]);
            if (parts.Length == 2) b.Password = Uri.UnescapeDataString(parts[1]);
        }
        // Sorğu sətrindən sslmode/timeout kimi əlavə key-ləri götür — əl ilə yığmaqla lazımi düymələri
        // qorumaq üçün Npgsql-in öz mapping-inə güvənirik; naməlum düymələri əlavə etmək təhlükəli olduğu üçün
        // buraxırıq.
        return b.ConnectionString;
    }

    private static string EnsureSslMode(string dsn)
    {
        if (dsn.Contains("Ssl Mode=", StringComparison.OrdinalIgnoreCase) ||
            dsn.Contains("SslMode=", StringComparison.OrdinalIgnoreCase)) return dsn;
        return dsn.TrimEnd(';') + ";Ssl Mode=Require";
    }
}
