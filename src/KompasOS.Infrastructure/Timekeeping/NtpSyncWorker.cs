using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Timekeeping;

/// <summary>
/// Saat sürüşməsi aşkarlandı — <c>NTP_MAX_DRIFT_SECONDS</c> həddi aşıldı.
/// <para>
/// Python <c>TimeDriftDetectedEvent</c> ekvivalenti. Hadisə <see cref="IDomainEventDispatcher"/>
/// ilə yayılır; hazırda layihədə <c>IDomainEventHandler&lt;&gt;</c> implementasiyası olmadığı
/// üçün FAKTİKİ təsir <see cref="NtpTimeSource"/>-dakı mandal (bütün vaxt-kritik əməliyyatlar
/// <c>Untrusted</c> olur) və <c>app.log</c>-dakı CRITICAL sətirdir — hadisə isə handler əlavə
/// olunan kimi işə düşür.
/// </para>
/// </summary>
public sealed record TimeDriftDetectedEvent(
    double DriftSeconds,
    double MaxAllowedSeconds,
    string NtpServer,
    string MachineName,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>
/// FAZA 6 / K-08 — periodik NTP yoxlaması. <b>Bu sinif olmadan bütün
/// <c>TimeTrustLevel.Untrusted</c> qapıları ÖLÜ KOD idi</b> (<c>MarkSyncFailed()</c>/
/// <c>MarkSyncSuccessful()</c> layihədə sıfır çağırışlı idi, vaxt isə lokal OS saatından
/// gəlirdi — yəni cərimə operatorun dəyişdirə bildiyi saat üzərində hesablanırdı).
///
/// <para>
/// <b>Açılışda DƏRHAL bir ölçmə</b> (gecikmə YOXDUR): tələb «startup-da və periodik»dir.
/// Ölçmə tamamlanana qədər <see cref="NtpTimeSource"/> <c>MonotonicEstimate</c> qaytarır —
/// yəni proqram açılır, lakin heç bir şey «server-təsdiqli» sayılmır.
/// </para>
///
/// <para>
/// <b>Root parametrləri HƏR DÖVRDƏ yenidən oxunur</b> (Python <c>_run</c> ilə eyni): Root
/// həddi və ya intervalı dəyişəndə növbəti gözləmə artıq yeni dəyərlədir, yenidən başlatma
/// tələb olunmur. Oxunan açarlar: <c>NTP_MAX_DRIFT_SECONDS</c>, <c>NTP_POLL_INTERVAL_SECONDS</c>,
/// <c>NTP_QUERY_TIMEOUT_SECONDS</c>, <c>NTP_SAMPLE_TTL_SECONDS</c>,
/// <c>NTP_MAX_ROUND_TRIP_SECONDS</c> — beşi də canlı <c>system_limits</c>-də mövcuddur.
/// </para>
///
/// <para>
/// <b>Konkurrensiya:</b> tək <c>BackgroundService</c> dövrəsi, <c>async</c>/<c>await</c>,
/// manual sap yoxdur. Bir dövrün istisnası servisi ÖLDÜRMÜR (Python «arxa fon sapı heç vaxt
/// ölməməlidir» qeydi) — <c>OfflineBufferDrainService</c> ilə eyni naxış.
/// </para>
/// </summary>
public sealed class NtpSyncWorker : BackgroundService
{
    /// <summary>
    /// Sınanan serverlər — Python <c>DEFAULT_SERVERS</c> ilə eyni sıra. Bunlar PROTOKOL
    /// seçimidir, siyasət deyil, ona görə <c>system_limits</c> açarı YARADILMIR (canlı bazada
    /// belə açar yoxdur və bu port DDL yaratmır).
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultServers = new[]
    {
        "pool.ntp.org",
        "time.windows.com",
        "time.google.com",
    };

    private readonly NtpTimeSource _source;
    private readonly SntpClient _client;
    private readonly ISystemLimits _limits;
    private readonly IConfigManager _config;
    private readonly IDomainEventDispatcher _events;
    private readonly ILogger<NtpSyncWorker> _log;
    private readonly IReadOnlyList<string> _servers;

    public NtpSyncWorker(
        NtpTimeSource source,
        SntpClient client,
        ISystemLimits limits,
        IConfigManager config,
        IDomainEventDispatcher events,
        ILogger<NtpSyncWorker> log,
        IReadOnlyList<string>? servers = null)
    {
        _source = source;
        _client = client;
        _limits = limits;
        _config = config;
        _events = events;
        _log = log;
        _servers = servers ?? DefaultServers;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            NtpSettings settings;
            try
            {
                settings = await ReadSettingsAsync(stoppingToken).ConfigureAwait(false);
                _source.UpdateLimits(settings.MaxDriftSeconds, settings.SampleTtlSeconds);
                await PollOnceAsync(settings, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Bir dövrün nasazlığı servisi dayandırmamalıdır.
                _log.LogError(ex, "NTP_POLL_CRASHED — növbəti dövrdə təkrar cəhd ediləcək.");
                settings = NtpSettings.Fallback;
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(settings.PollIntervalSeconds), stoppingToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>
    /// Serverləri sırayla yoxlayır, İLK uğurlu cavabı qəbul edir. Test/diaqnostika üçün
    /// ayrıca çağırıla bilər.
    /// </summary>
    /// <returns>Qəbul edilmiş ölçmə, heç biri cavab vermədisə <c>null</c>.</returns>
    public async Task<NtpSample?> PollOnceAsync(NtpSettings settings, CancellationToken ct = default)
    {
        var errors = new List<string>();
        foreach (var server in _servers)
        {
            NtpSample sample;
            try
            {
                sample = await _client.QueryAsync(
                    server,
                    TimeSpan.FromSeconds(settings.QueryTimeoutSeconds),
                    TimeSpan.FromSeconds(settings.MaxRoundTripSeconds),
                    ct).ConfigureAwait(false);
            }
            catch (NtpException ex)
            {
                errors.Add(ex.Message);
                continue;
            }

            var (exceeded, cleared) = _source.Accept(
                sample, settings.MaxDriftSeconds, settings.SampleTtlSeconds);

            if (exceeded)
            {
                _log.LogCritical(
                    "TIME_DRIFT_DETECTED — lokal saat NTP-dən {Drift:0.###} s fərqlənir (hədd {Max:0.###} s). " +
                    "Vaxt-kritik əməliyyatlar (PIN handshake, manual override, cərimə) BLOKLANDI. " +
                    "server={Server} machine={Machine}",
                    sample.OffsetSeconds, settings.MaxDriftSeconds, sample.Server, Environment.MachineName);

                await DispatchDriftAsync(sample, settings.MaxDriftSeconds, ct).ConfigureAwait(false);
            }
            else if (cleared)
            {
                _log.LogWarning(
                    "TIME_DRIFT_CLEARED — sürüşmə hədd daxilinə qayıtdı ({Drift:0.###} s). server={Server}",
                    sample.OffsetSeconds, sample.Server);
            }
            else
            {
                _log.LogInformation(
                    "NTP_SAMPLE_OK drift={Drift:0.###}s delay={Delay:0.###}s stratum={Stratum} server={Server}",
                    sample.OffsetSeconds, sample.DelaySeconds, sample.Stratum, sample.Server);
            }

            return sample;
        }

        var failures = _source.RecordFailure();
        // Sükutlu uğursuzluq YOXDUR: ölçmə alınmadıqda vaxt «server-təsdiqli» sayılmır və
        // səbəb app.log-da görünür (System Health Monitor bu sətri oxuyur).
        _log.LogWarning(
            "NTP_UNREACHABLE — heç bir server cavab vermədi; vaxt yoxlanıla bilmir " +
            "(trust=MonotonicEstimate, kritik əməliyyatlar qeydə alınır). " +
            "consecutiveFailures={Failures} servers={Servers} errors={Errors}",
            failures, string.Join(",", _servers), string.Join(" | ", errors));
        return null;
    }

    private async Task DispatchDriftAsync(NtpSample sample, double maxDrift, CancellationToken ct)
    {
        try
        {
            await _events.DispatchAllAsync(
                new IDomainEvent[]
                {
                    new TimeDriftDetectedEvent(
                        sample.OffsetSeconds, maxDrift, sample.Server,
                        Environment.MachineName, DateTimeOffset.UtcNow),
                }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Abunəçinin nasazlığı ölçməni pozmamalıdır — mandal onsuz da qoyulub.
            _log.LogError(ex, "NTP_EVENT_PUBLISH_FAILED");
        }
    }

    /// <summary>
    /// Root parametrləri. Tenant scope config-dəki <c>TenantId</c>-dən gəlir — Root scope-a
    /// düşmək başqa tenant-ın dəyərini oxuya bilərdi (Wave 7 tenant izolyasiyası).
    /// </summary>
    internal async Task<NtpSettings> ReadSettingsAsync(CancellationToken ct)
    {
        TenantScope scope;
        try
        {
            var cfg = await _config.LoadAsync(ct).ConfigureAwait(false);
            scope = cfg?.TenantId is Guid tenantId && tenantId != Guid.Empty
                ? TenantScope.Create(tenantId)
                : TenantScope.Root;
        }
        catch (Exception ex)
        {
            // Config oxuna bilmirsə NTP yoxlaması DAYANMAMALIDIR — fallback dəyərlərlə davam.
            _log.LogWarning(ex, "NTP_LIMITS_TENANT_UNKNOWN — fallback limitlərlə davam edilir.");
            return NtpSettings.Fallback;
        }

        return new NtpSettings(
            await ReadPositiveAsync(scope, SystemLimitKey.NtpMaxDriftSeconds, ct).ConfigureAwait(false),
            await ReadPositiveAsync(scope, SystemLimitKey.NtpPollIntervalSeconds, ct).ConfigureAwait(false),
            await ReadPositiveAsync(scope, SystemLimitKey.NtpQueryTimeoutSeconds, ct).ConfigureAwait(false),
            await ReadPositiveAsync(scope, SystemLimitKey.NtpSampleTtlSeconds, ct).ConfigureAwait(false),
            await ReadPositiveAsync(scope, SystemLimitKey.NtpMaxRoundTripSeconds, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// <c>GetDecimalAsync</c> (int DEYİL): <c>NTP_QUERY_TIMEOUT_SECONDS</c> və
    /// <c>NTP_MAX_ROUND_TRIP_SECONDS</c> canlı bazada kəsr dəyərlərdir ("3.0", "2.0") —
    /// <c>GetIntAsync</c> onları parse edə bilməyib <c>0</c> qaytarardı, yəni taymaut sıfır olar
    /// və HƏR ölçmə uğursuz sayılardı.
    /// <para>
    /// Sıfır/mənfi dəyər də rədd edilir: Root panelə «0» yazılması NTP yoxlamasını sükutla
    /// söndürərdi. Belə halda <see cref="DefaultLimits"/> dəyəri işlədilir və səbəb loglanır.
    /// </para>
    /// </summary>
    private async Task<double> ReadPositiveAsync(TenantScope scope, SystemLimitKey key, CancellationToken ct)
    {
        var raw = (double)await _limits.GetDecimalAsync(scope, key, ct).ConfigureAwait(false);
        if (raw > 0) return raw;

        var fallback = FallbackOf(key);
        _log.LogWarning(
            "NTP_LIMIT_INVALID key={Key} value={Value} — fallback {Fallback} işlədilir.",
            key, raw, fallback);
        return fallback;
    }

    internal static double FallbackOf(SystemLimitKey key) =>
        double.TryParse(DefaultLimits.Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0
            ? v
            : 60.0;
}

/// <summary>Bir dövrün qüvvədə olan NTP parametrləri (hamısı saniyə).</summary>
public readonly record struct NtpSettings(
    double MaxDriftSeconds,
    double PollIntervalSeconds,
    double QueryTimeoutSeconds,
    double SampleTtlSeconds,
    double MaxRoundTripSeconds)
{
    /// <summary>Root oxunuşu mümkün olmadıqda — <see cref="DefaultLimits"/> dəyərləri.</summary>
    public static NtpSettings Fallback => new(
        NtpSyncWorker.FallbackOf(SystemLimitKey.NtpMaxDriftSeconds),
        NtpSyncWorker.FallbackOf(SystemLimitKey.NtpPollIntervalSeconds),
        NtpSyncWorker.FallbackOf(SystemLimitKey.NtpQueryTimeoutSeconds),
        NtpSyncWorker.FallbackOf(SystemLimitKey.NtpSampleTtlSeconds),
        NtpSyncWorker.FallbackOf(SystemLimitKey.NtpMaxRoundTripSeconds));
}
