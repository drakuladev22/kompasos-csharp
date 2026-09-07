using System;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Jobs;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Persistence;

/// <summary>
/// SPEC Faza 11 planlayıcısının TETİKLƏYİCİSİ — blocker-dən sonrakı ən ciddi ölü port (#22).
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="JobRunnerUseCase"/> tam yazılmışdı (lease, catch-up,
/// ağır/yüngül ayrımı, təkrar cəhd), DI-da da qeydiyyatdaydı — LAKİN iki səbəbdən heç vaxt
/// işləmirdi: (a) konstruktoru <c>string instanceId</c> tələb edir, konteynerdə isə
/// <c>string</c> qeydiyyatı yoxdur — resolve anında istisna atılırdı; (b) <c>RunDueAsync</c>
/// bütün repoda heç yerdən çağırılmırdı və reyestr BOŞ idi. Yəni «gecə işləri» adlı
/// mexanizm mövcud görünür, sıfır iş görürdü.
/// </para>
///
/// <para>
/// <b>Niyə ayrıca worker, mövcud işçilərə əlavə deyil:</b> mövcud fon işçiləri (davamiyyət,
/// eskalasiya) HƏR TENANT üçün öz dövrəsini qurur. Planlayıcı isə <b>lease</b> ilə işləyir —
/// eyni şirkətə bağlı iki maşın eyni gecə işini İKİ DƏFƏ icra etməməlidir. Lease məntiqi
/// use-case-dədir; worker yalnız onu vaxtında çağırır.
/// </para>
///
/// <para>
/// <b>Instansiya kimliyi:</b> maşın adı + proses nömrəsi. Lease sahibi məhz bununla
/// tanınır — iki maşın eyni kimliyi daşısaydı, biri digərinin lease-ini oğurlayardı.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class NightlyJobWorker : BackgroundService
{
    /// <summary>
    /// Tur aralığı. Planlayıcının özü «slot» məntiqi ilə işləyir (son keçmiş sərhəd), ona
    /// görə tez-tez soruşmaq təkrar icra yaratmır — sadəcə gecikməni azaldır.
    /// </summary>
    private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(20);

    /// <summary>Açılışda DB hovuzu və config paralel qurulur — dərhal soruşmaq erkəndir.</summary>
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(3);

    private readonly JobRunnerUseCase _runner;
    private readonly IConfigManager _config;
    private readonly ILogger<NightlyJobWorker> _log;

    public NightlyJobWorker(JobRunnerUseCase runner, IConfigManager config, ILogger<NightlyJobWorker> log)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>
    /// Bu maşının planlayıcı kimliyi: <c>MAŞIN-ADI/proses</c>.
    /// <c>Environment.MachineName</c> boş ola bilməz, lakin fail-closed sentinel saxlanılır —
    /// boş kimlik use-case tərəfindən istisna ilə rədd edilir.
    /// </summary>
    public static string BuildInstanceId() =>
        $"{(string.IsNullOrWhiteSpace(Environment.MachineName) ? "unknown-host" : Environment.MachineName)}" +
        $"/{Environment.ProcessId}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_runner.RegisteredJobKeys.Count == 0)
        {
            // Reyestr boşdursa dövrə qurmağın mənası yoxdur — və bu, sükutla keçilməməlidir:
            // «planlayıcı işləyir» sanılıb heç nə icra edilməməsi məhz bu qüsurun özü idi.
            _log.LogWarning("NIGHTLY_JOBS_EMPTY — planlayıcıya heç bir iş qeydiyyatdan keçməyib.");
            return;
        }

        _log.LogInformation("NIGHTLY_JOBS_READY instance={Instance} jobs={Jobs}",
            _runner.InstanceId, string.Join(",", _runner.RegisteredJobKeys));

        try { await Task.Delay(StartupDelay, stoppingToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunAllTenantsAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Bir turun uğursuzluğu planlayıcını ÖLDÜRMÜR (Python dərsi: fon sapı
                // heç vaxt ölməməlidir). Lease onsuz da vaxtı çatanda azad olur.
                _log.LogWarning(ex, "NIGHTLY_JOBS_TICK_FAILED — növbəti turda təkrar cəhd ediləcək.");
            }

            try { await Task.Delay(TickInterval, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>
    /// Bu quraşdırmanın tenant-ları üzrə gedir. Config-də tenant varsa yalnız o —
    /// vendor maşınında isə <c>license_tenants</c> sətirləri.
    /// </summary>
    private async Task RunAllTenantsAsync(CancellationToken ct)
    {
        var cfg = await _config.LoadAsync(ct).ConfigureAwait(false);
        if (cfg?.TenantId is Guid pinned)
        {
            await RunOneAsync(pinned, ct).ConfigureAwait(false);
            return;
        }

        var source = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (source is null) return;

        await using var conn = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "SELECT tenant_id FROM kompasos.license_tenants WHERE status <> 'DEAKTIV'", conn);

        var tenants = new System.Collections.Generic.List<Guid>();
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await r.ReadAsync(ct).ConfigureAwait(false)) tenants.Add(r.GetGuid(0));
        }

        foreach (var tenant in tenants)
            await RunOneAsync(tenant, ct).ConfigureAwait(false);
    }

    private async Task RunOneAsync(Guid tenantId, CancellationToken ct)
    {
        // `includeHeavy: true` — bu, GUI axını deyil, fon işçisidir; ağır işlərin burada
        // icra olunmaması onları ƏBƏDİ icrasız qoyardı (başqa çağıran yoxdur).
        var report = await _runner.RunDueAsync(tenantId, includeHeavy: true, ct).ConfigureAwait(false);
        if (report.Executed > 0)
        {
            _log.LogInformation(
                "NIGHTLY_JOBS_RUN tenant={Tenant} executed={Executed} succeeded={Succeeded} failed={Failed}",
                tenantId, report.Executed, report.Succeeded, report.FailedJobs.Count);
        }

        foreach (var failed in report.FailedJobs)
            _log.LogWarning("NIGHTLY_JOB_FAILED tenant={Tenant} job={Job}", tenantId, failed);
    }
}
