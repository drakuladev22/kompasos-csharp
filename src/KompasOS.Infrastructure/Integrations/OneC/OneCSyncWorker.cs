using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Integrations;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Database;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Integrations.OneC;

/// <summary>
/// FAZA 6 / Y-44 + Y-48 — 1C satış sinxronizasiyasını DÖVRİ işlədən arxa-fon servisi
/// (Python <c>erp/sync_worker.py</c> qarşılığı).
///
/// <para>
/// <b>Nə sınmışdı:</b> sinxronizasiyanı işə salacaq HEÇ NƏ yox idi — konnektorların
/// <c>SyncSalesPointsAsync</c>-i heç yerdən çağırılmırdı. Yəni 1C konfiqurasiya edilsə belə
/// satışlar HEÇ VAXT gəlmirdi və heç bir xəta görünmürdü.
/// </para>
///
/// <para>
/// <b>Hər serverin öz intervalı var</b> (<c>erp_servers.sync_interval_seconds</c>): kassa
/// serveri dəqiqədə bir, anbar serveri saatda bir yoxlana bilər. Tək qlobal interval ya
/// birini gecikdirər, ya digərini lazımsız yükləyərdi.
/// </para>
///
/// <para>
/// <b>Paralellik məhduddur</b> (<c>ERP_SYNC_MAX_PARALLEL_SERVERS</c>): on serveri eyni anda
/// çəksəydik həm 1C tərəfi, həm Postgres hovuzu yüklənərdi. Hədd sənədləri atmır — dövrü
/// sıraya salır.
/// </para>
///
/// <para>
/// <b>Ardıcıl uğursuzluqda geri çəkilmə:</b> <c>consecutive_failures</c> artdıqca interval
/// eksponensial uzanır. Sönmüş serveri hər dəqiqə döyəcləmək logu doldurar və real
/// problemləri gizlədərdi.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class OneCSyncWorker : BackgroundService
{
    /// <summary>Açılışda gözləmə — DI/konfiqurasiyanın qurulmasını gözləyirik.</summary>
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(45);

    /// <summary>Planlayıcı tiki. Hansı serverin vaxtı çatdığı hər tikdə yoxlanılır.</summary>
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(30);

    /// <summary>Geri çəkilmənin tavanı — sonsuz uzanma serveri «unudardı».</summary>
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(1);

    private readonly OneCSalesSyncUseCase _sync;
    private readonly OneCConnectorSelector _selector;
    private readonly IConfigManager _config;
    private readonly SecretCipher _cipher;
    private readonly ISystemLimits _limits;
    private readonly ILogger<OneCSyncWorker> _log;

    private readonly Dictionary<Guid, DateTimeOffset> _nextRunAt = new();

    public OneCSyncWorker(
        OneCSalesSyncUseCase sync,
        OneCConnectorSelector selector,
        IConfigManager config,
        SecretCipher cipher,
        ISystemLimits limits,
        ILogger<OneCSyncWorker> log)
    {
        _sync = sync ?? throw new ArgumentNullException(nameof(sync));
        _selector = selector ?? throw new ArgumentNullException(nameof(selector));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _cipher = cipher ?? throw new ArgumentNullException(nameof(cipher));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(StartupDelay, stoppingToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunDueServersAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Bir tikin uğursuzluğu servisi DAYANDIRMAMALIDIR — növbəti tikdə təkrar.
                _log.LogError(ex, "ONEC_SYNC_TICK_FAILED — növbəti tikdə təkrar cəhd ediləcək.");
            }

            try { await Task.Delay(TickInterval, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Vaxtı çatmış serverləri işlədir. Test/diaqnostika üçün ayrıca çağırıla bilər.</summary>
    public async Task<IReadOnlyList<OneCSyncReport>> RunDueServersAsync(CancellationToken ct = default)
    {
        var servers = await LoadServersAsync(ct).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;

        var due = servers
            .Where(s => !_nextRunAt.TryGetValue(s.ServerId, out var next) || next <= now)
            .ToList();

        if (due.Count == 0) return Array.Empty<OneCSyncReport>();

        var maxParallel = Math.Max(1, await _limits
            .GetIntAsync(TenantScope.Root, SystemLimitKey.ErpSyncMaxParallelServers, ct)
            .ConfigureAwait(false));

        var reports = new List<OneCSyncReport>(due.Count);
        using var gate = new SemaphoreSlim(maxParallel);

        var tasks = due.Select(async server =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var report = await RunOneAsync(server, ct).ConfigureAwait(false);
                lock (reports) { if (report is not null) reports.Add(report); }
            }
            finally { gate.Release(); }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return reports;
    }

    private async Task<OneCSyncReport?> RunOneAsync(ErpServerRow server, CancellationToken ct)
    {
        var connector = _selector.For(server.ConnectorType, server.ServerName);
        if (connector is null)
        {
            // Konfiqurasiya boşluğudur, xəta deyil — lakin serveri hər 30 saniyədə yenidən
            // yoxlamağın mənası yoxdur.
            Schedule(server, TimeSpan.FromMinutes(15));
            return null;
        }

        string password;
        try
        {
            password = _cipher.Decrypt(server.PasswordEncrypted);
        }
        catch (Exception ex)
        {
            // Deşifrə alınmırsa parol AÇIQ şəkildə göndərilmir — sinxron dayanır.
            _log.LogError(ex,
                "ONEC_PASSWORD_UNREADABLE server={Server} — şifrələnmiş parol açılmadı (açar rotasiyası?).",
                server.ServerName);
            Schedule(server, TimeSpan.FromMinutes(15));
            return null;
        }

        var scope = TenantScope.Create(server.TenantId);
        var connection = new OneCServerConnection(
            server.ServerId, server.TenantId, server.ServerName, server.Host, server.Port,
            server.UseHttps, server.Infobase, server.Username, password,
            OneCDocumentMapping.Default);

        var report = await _sync.SyncServerAsync(scope, connector, connection, ct).ConfigureAwait(false);

        // Kəsilmiş dövr DƏRHAL davam edir: qalıq növbəti dövrdə gəlməlidir, 10 dəqiqə
        // sonra yox (ilk sinxronizasiyada arxiv böyük olur).
        var delay = report.Truncated
            ? TimeSpan.Zero
            : BackoffFor(server.ConsecutiveFailures + (report.Failed ? 1 : 0),
                         TimeSpan.FromSeconds(Math.Max(30, server.SyncIntervalSeconds)));

        Schedule(server, delay);

        _log.Log(report.Failed ? LogLevel.Warning : LogLevel.Information,
            "ONEC_SYNC server={Server} fetched={Fetched} inserted={Inserted} review={Review} " +
            "pages={Pages} truncated={Truncated} error={Error}",
            server.ServerName, report.Fetched, report.Inserted, report.NeedsReview,
            report.Pages, report.Truncated, report.Error);

        return report;
    }

    private void Schedule(ErpServerRow server, TimeSpan delay)
        => _nextRunAt[server.ServerId] = DateTimeOffset.UtcNow + delay;

    /// <summary>
    /// Ardıcıl uğursuzluqda eksponensial geri çəkilmə (tavan <see cref="MaxBackoff"/>).
    /// Sönmüş serveri hər dəqiqə döyəcləmək logu doldurar və real problemləri gizlədərdi.
    /// </summary>
    internal static TimeSpan BackoffFor(int consecutiveFailures, TimeSpan baseInterval)
    {
        if (consecutiveFailures <= 0) return baseInterval;
        var factor = Math.Pow(2, Math.Min(consecutiveFailures, 10));
        var delay = TimeSpan.FromSeconds(baseInterval.TotalSeconds * factor);
        return delay > MaxBackoff ? MaxBackoff : delay;
    }

    /// <summary>
    /// Sinxronizasiyaya AÇIQ serverlər. Root scope ilə oxunur — worker bütün kirayəçilərin
    /// serverlərini planlayır, hər sinxron isə ÖZ tenant scope-u ilə gedir.
    /// </summary>
    private async Task<IReadOnlyList<ErpServerRow>> LoadServersAsync(CancellationToken ct)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return Array.Empty<ErpServerRow>();

        await using var session = await src.OpenScopedAsync(TenantScope.Root, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT id, tenant_id, server_name, host, port, use_https, infobase, username,
                   password_encrypted, connector_type, sync_interval_seconds, consecutive_failures
              FROM kompasos.erp_servers
             -- `DISABLED` bu enum-un etiketi DEYİL: `kompasos.erp_server_status` yalnız
             -- ACTIVE/INACTIVE/ERROR daşıyır. Köhnə şərt hər tikdə 22P02 ilə düşürdü, yəni
             -- 1C sinxronu HEÇ VAXT işləmirdi — server siyahısı oxuna bilmədiyi üçün.
             -- `ERROR` QƏSDƏN daxildir: server açıqdır, sadəcə son cəhd uğursuz olub
             -- (`SupabaseErpServerRepository.StatusFromDb` da onu Active kimi oxuyur) —
             -- xaric etsəydik, bir dəfə uğursuz olan server əbədi sinxrondan düşərdi.
             WHERE status IN ('ACTIVE', 'ERROR')
               AND COALESCE(password_encrypted, '') <> ''", session.Connection);

        var rows = new List<ErpServerRow>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new ErpServerRow(
                ServerId: r.GetGuid(0),
                TenantId: r.GetGuid(1),
                ServerName: r.GetString(2),
                Host: r.GetString(3),
                Port: r.GetInt32(4),
                UseHttps: r.GetBoolean(5),
                Infobase: r.GetString(6),
                Username: r.GetString(7),
                PasswordEncrypted: r.GetString(8),
                ConnectorType: r.IsDBNull(9) ? null : r.GetString(9),
                SyncIntervalSeconds: r.GetInt32(10),
                ConsecutiveFailures: r.GetInt32(11)));
        }
        return rows;
    }

    private sealed record ErpServerRow(
        Guid ServerId, Guid TenantId, string ServerName, string Host, int Port, bool UseHttps,
        string Infobase, string Username, string PasswordEncrypted, string? ConnectorType,
        int SyncIntervalSeconds, int ConsecutiveFailures);
}
