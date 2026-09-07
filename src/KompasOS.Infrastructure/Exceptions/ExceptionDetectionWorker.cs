using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Exceptions;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Application.Exceptions;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Exceptions;

/// <summary>
/// FAZA 6 / Y-34 + Y-10 — aşkarlama qaydalarını DÖVRİ işlədən proses.
///
/// <para>
/// <b>Nə sınmışdı (bu sessiyada mənim buraxdığım boşluq):</b> Y-34 qayda reyestrini
/// (<see cref="ExceptionRuleRegistry{TFacts}"/>) və Y-10 qaydasını
/// (<see cref="OverdueFaceEnrollmentRule"/>) yazdım, lakin
/// <see cref="ExceptionEngineUseCase.RunRulesAsync"/>-i ÇAĞIRAN heç nə qoymadım.
/// Yəni motor qurulmuşdu, qayda yazılmışdı — və heç vaxt İCRA OLUNMURDU. Bu, məhz
/// auditin bağlamağa çalışdığı qüsur sinfidir: «kod var, çağıranı yoxdur».
/// </para>
///
/// <para>
/// <b>GÜNDƏ BİR DƏFƏ.</b> Tapıntıların dedupe açarı «işçi + gün» formasındadır
/// (<c>OverdueFaceEnrollmentRule</c>), yəni gün ərzində təkrar icra yeni sətir yaratmır —
/// lakin hər 30 saniyədə bütün heyəti sorğulamaq mənasız yükdür. Sonuncu icra günü
/// yadda saxlanılır.
/// </para>
///
/// <para>
/// <b>Bir kirayəçinin uğursuzluğu digərlərini dayandırmır.</b> Çox-kirayəçili
/// quraşdırmada bir şirkətin sxem qüsuru bütün gecə dövrəsini kor edərdi.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ExceptionDetectionWorker : BackgroundService
{
    /// <summary>Açılışda gözləmə — DI/konfiqurasiya qurulsun.</summary>
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Planlayıcı tiki — «bu gün icra olundumu» yoxlaması.
    ///
    /// <para>
    /// <b>FALLBACK</b> — həqiqi mənbə <c>system_limits.WORKER_EXCEPTION_SCAN_MINUTES</c> (#82).
    /// Əvvəl <c>static readonly</c> idi: nə DI, nə konfiqurasiya ilə dəyişdirilə bilmirdi,
    /// yəni müştəri istisna aşkarlamasını nə sıxlaşdıra, nə seyrəldə bilirdi.
    /// </para>
    /// </summary>
    private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(15);

    /// <summary>Root parametri oxuna bilməsə fallback qalır — işçi DAYANMIR.</summary>
    private async Task<TimeSpan> ResolveIntervalAsync(CancellationToken ct)
    {
        if (_limits is null) return TickInterval;
        try
        {
            var minutes = await _limits
                .GetIntAsync(KompasOS.Core.Domain.Auth.TenantScope.Root,
                             KompasOS.Core.Domain.Policies.SystemLimitKey.WorkerExceptionScanMinutes, ct)
                .ConfigureAwait(false);
            return minutes is > 0 and <= 1440 ? TimeSpan.FromMinutes(minutes) : TickInterval;
        }
        catch (Exception) { return TickInterval; }
    }

    private readonly ExceptionEngineUseCase _engine;
    private readonly FaceEnrollmentUseCase _faceEnrollment;
    private readonly IConfigManager _config;
    private readonly IServerClock _clock;
    private readonly ILogger<ExceptionDetectionWorker> _log;
    private readonly KompasOS.Core.Domain.Policies.ISystemLimits? _limits;

    /// <summary>Kirayəçi başına sonuncu uğurlu icra günü.</summary>
    private readonly Dictionary<Guid, DateOnly> _lastRunOn = new();

    public ExceptionDetectionWorker(
        ExceptionEngineUseCase engine,
        FaceEnrollmentUseCase faceEnrollment,
        IConfigManager config,
        IServerClock clock,
        ILogger<ExceptionDetectionWorker> log,
        KompasOS.Core.Domain.Policies.ISystemLimits? limits = null)
    {
        _limits = limits;
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _faceEnrollment = faceEnrollment ?? throw new ArgumentNullException(nameof(faceEnrollment));
        _config = config ?? throw new ArgumentNullException(nameof(config));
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
                await RunDueTenantsAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "EXCEPTION_DETECTION_TICK_FAILED — növbəti tikdə təkrar cəhd.");
            }

            try { await Task.Delay(await ResolveIntervalAsync(stoppingToken).ConfigureAwait(false), stoppingToken)
                    .ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>
    /// Bu gün hələ icra olunmamış kirayəçilər üçün aşkarlama dövrəsi.
    /// Test/diaqnostika üçün ayrıca çağırıla bilər.
    /// </summary>
    public async Task<IReadOnlyList<EngineRunReport>> RunDueTenantsAsync(CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            // Dedupe açarı GÜNə bağlıdır — doğrulanmamış saatla icra eyni tapıntını
            // səhv günə yazar və ya günü «atlayar».
            _log.LogWarning("EXCEPTION_DETECTION_SKIPPED — server saatı doğrulanmayıb.");
            return Array.Empty<EngineRunReport>();
        }

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var tenants = await LoadTenantsAsync(ct).ConfigureAwait(false);
        var reports = new List<EngineRunReport>();

        foreach (var tenantId in tenants)
        {
            ct.ThrowIfCancellationRequested();

            if (_lastRunOn.TryGetValue(tenantId, out var last) && last == today) continue;

            try
            {
                var report = await RunOneAsync(tenantId, today, ct).ConfigureAwait(false);
                reports.Add(report);
                _lastRunOn[tenantId] = today;

                _log.Log(report.RulesFailed > 0 ? LogLevel.Warning : LogLevel.Information,
                    "EXCEPTION_DETECTION tenant={Tenant} rules={Rules} accepted={Accepted} " +
                    "failed={Failed} truncated={Truncated}",
                    tenantId, report.RulesRun, report.TotalAccepted, report.RulesFailed,
                    report.AnyTruncated);
            }
            catch (Exception ex)
            {
                // Bir kirayəçinin uğursuzluğu qalanlarını DAYANDIRMIR. `_lastRunOn`
                // YAZILMIR — növbəti tikdə yenidən cəhd edilir.
                _log.LogError(ex, "EXCEPTION_DETECTION_TENANT_FAILED tenant={Tenant}", tenantId);
            }
        }

        return reports;
    }

    private async Task<EngineRunReport> RunOneAsync(Guid tenantId, DateOnly today, CancellationToken ct)
    {
        var scope = TenantScope.Create(tenantId);

        // Reyestr HƏR dövrədə yenidən qurulur: qayda obyektləri vəziyyətsizdir və
        // sinif səviyyəsində saxlamaq onları kirayəçilər arasında paylaşardı.
        var registry = new ExceptionRuleRegistry<OverdueFaceEnrollmentFacts>()
            .Register(new OverdueFaceEnrollmentRule());

        var facts = await _faceEnrollment.BuildOverdueFactsAsync(scope, today, ct).ConfigureAwait(false);

        return await _engine.RunRulesAsync(tenantId, registry, facts, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Bu bazadakı kirayəçilər.
    /// <para>
    /// <c>vendor.tenants</c> DEYİL, <c>kompasos.employees</c> üzərindən oxunur: vendor sxemi
    /// RLS ilə yalnız master-a açıqdır və adi quraşdırmada boş qayıdardı. İşçisi olan
    /// kirayəçi isə məhz qaydanın maraqlandığı dəstdir.
    /// </para>
    /// </summary>
    private async Task<IReadOnlyList<Guid>> LoadTenantsAsync(CancellationToken ct)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return Array.Empty<Guid>();

        await using var session = await src.OpenScopedAsync(TenantScope.Root, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "SELECT DISTINCT tenant_id FROM kompasos.employees WHERE is_active = TRUE",
            session.Connection);

        var ids = new List<Guid>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) ids.Add(r.GetGuid(0));
        return ids;
    }
}
