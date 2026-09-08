using System;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Vendor;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Vendor;

/// <summary>
/// #19 — GÜNDƏLİK telemetriya hesabatını hazırlayıb göndərən fon işçisi.
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="VendorTelemetryUseCase"/> tam yazılmışdı, vendor paneli
/// telemetriya qrafikini göstərməyə hazır idi və anbar da mövcud idi — LAKİN
/// <c>ReportAsync</c>-i çağıran HEÇ NƏ yox idi. Vendor paneli həmişə boş qalırdı: «müştəri
/// proqramı ümumiyyətlə işlədirmi, neçə çökmə var?» sualının cavabı mövcud deyildi.
/// </para>
///
/// <para>
/// <b>Pəncərə DÜNƏNdir, bugün DEYİL:</b> natamam gün göndərilsəydi, hər tikdə eyni gün üçün
/// getdikcə artan rəqəmlər yazılardı və qrafik günün saatından asılı olaraq dəyişərdi.
/// Sərhəd yarı-açıqdır (<c>[start, end)</c>) — sərhəd günü iki hesabatda təkrarlanmır.
/// </para>
///
/// <para>
/// <b>Gündə BİR dəfə:</b> son göndərilən gün yadda saxlanılır. Tik 6 saatlıqdır ki, proqram
/// gün ərzində açılıb-bağlansa da hesabat itməsin — lakin eyni gün üçün ikinci hesabat
/// GÖNDƏRİLMİR.
/// </para>
///
/// <para>
/// <b>Uğursuzluq proqramı DAYANDIRMIR:</b> telemetriya köməkçi axındır. Xəta loglanır və
/// növbəti tikdə yenidən cəhd edilir — həmin gün üçün möhür qoyulmur.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class TelemetryReportWorker : BackgroundService
{
    /// <summary>Açılışda gözləmə — DI/konfiqurasiya qurulsun, login gözlənilsin.</summary>
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(3);

    /// <summary>
    /// Tik. <b>Root parametri DEYİL</b>: hesabatın MƏZMUNU gündəlikdir, tik isə yalnız
    /// «proqram açıq olanda tuta bilim» mexanizmidir — Root-a verilsəydi iki fərqli
    /// anlayış bir parametrə yığılardı.
    /// </summary>
    private static readonly TimeSpan TickInterval = TimeSpan.FromHours(6);

    private readonly VendorTelemetryUseCase _telemetry;
    private readonly ITelemetryMetricsSource _metrics;
    private readonly IAmbientTenantContext _ambient;
    private readonly IServerClock _clock;
    private readonly ILogger<TelemetryReportWorker> _log;

    /// <summary>Son göndərilən gün (UTC) — gündə bir dəfə qaydasının daşıyıcısı.</summary>
    private DateOnly? _lastReportedDay;

    public TelemetryReportWorker(
        VendorTelemetryUseCase telemetry,
        ITelemetryMetricsSource metrics,
        IAmbientTenantContext ambient,
        IServerClock clock,
        ILogger<TelemetryReportWorker> log)
    {
        _telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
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
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "TELEMETRY_TICK_FAILED — növbəti tikdə təkrar cəhd ediləcək.");
            }

            try { await Task.Delay(TickInterval, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Bir tik. <c>internal</c> — test onu birbaşa çağıra bilsin deyə.</summary>
    internal async Task<TelemetryTickResult> RunOnceAsync(CancellationToken ct)
    {
        var current = _ambient.Current;
        if (current is null)
        {
            // Login olunmayıb və ya Root sessiyadır — telemetriya bir şirkətə aiddir.
            // Bu, xəta DEYİL: proqram kiosk rejimində login gözləyə bilər.
            return TelemetryTickResult.NoTenant;
        }

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var reportDay = today.AddDays(-1);

        if (_lastReportedDay == reportDay) return TelemetryTickResult.AlreadyReported;

        var start = new DateTimeOffset(reportDay.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var end = start.AddDays(1);

        var metrics = await _metrics.CollectAsync(current.Scope, start, end, ct).ConfigureAwait(false);

        var result = await _telemetry.ReportAsync(
            current.TenantId, start, end,
            metrics.DailyActiveUsers, metrics.TotalFinesIssued,
            metrics.SyncConflicts, metrics.CrashCount, metrics.AppVersion, ct).ConfigureAwait(false);

        if (result.Outcome != VendorTelemetryOutcome.Ok)
        {
            // Möhür QOYULMUR — növbəti tikdə eyni gün üçün yenidən cəhd edilsin.
            _log.LogWarning("TELEMETRY_REPORT_REJECTED outcome={Outcome} day={Day}", result.Outcome, reportDay);
            return TelemetryTickResult.Rejected;
        }

        _lastReportedDay = reportDay;
        _log.LogInformation(
            "TELEMETRY_REPORTED day={Day} dau={Dau} fines={Fines} conflicts={Conflicts} crashes={Crashes}",
            reportDay, metrics.DailyActiveUsers, metrics.TotalFinesIssued,
            metrics.SyncConflicts, metrics.CrashCount);
        return TelemetryTickResult.Reported;
    }
}

/// <summary>Bir tikin nəticəsi — test və jurnal üçün.</summary>
public enum TelemetryTickResult
{
    /// <summary>Hesabat göndərildi.</summary>
    Reported = 0,
    /// <summary>Həmin gün üçün artıq göndərilib.</summary>
    AlreadyReported = 1,
    /// <summary>Aktiv kirayəçi yoxdur (login gözlənilir və ya Root sessiya).</summary>
    NoTenant = 2,
    /// <summary>Use-case rədd etdi (məs. doğrulanmamış saat) — möhür qoyulmadı.</summary>
    Rejected = 3,
}
