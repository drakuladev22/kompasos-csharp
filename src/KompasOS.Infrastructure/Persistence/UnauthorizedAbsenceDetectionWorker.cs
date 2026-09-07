using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Persistence;

/// <summary>
/// SPEC <c>detect_absences</c> planlayıcısı — gün sonunda «İCAZƏSİZ QAYIB» aşkarlanması.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>is_unauthorized_absence</c> sütununu OXUYAN yerlər var idi (aylıq
/// hesabatın «icazəsiz qayıb» sütunu, işçi-itkisi riski), lakin onu YAZAN heç nə yox idi.
/// Nəticədə ay ərzində 10 planlı günə gəlməyən işçi HR-ə «0 icazəsiz qayıb» kimi görünürdü.
/// </para>
///
/// <para>
/// <b>Niyə saatda bir:</b> qərar gün sərhədinə bağlıdır və sərhəd hər mağazanın öz
/// qurşağındadır — saatlıq tur bütün qurşaqları bir sutkada tutur. Daha tez-tez sorğu heç
/// nə qazandırmır, çünki dəyişən yeganə şey təqvim günüdür.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class UnauthorizedAbsenceDetectionWorker : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(5);
    /// <summary>
    /// <b>FALLBACK</b> — həqiqi mənbə <c>system_limits.WORKER_ABSENCE_SCAN_MINUTES</c> (#82).
    /// Əvvəl bu dəyər <c>static readonly</c> idi: nə DI, nə konfiqurasiya ilə
    /// dəyişdirilə bilmirdi.
    /// </summary>
    private static readonly TimeSpan TickInterval = TimeSpan.FromHours(1);

    /// <summary>Root parametri oxuna bilməsə fallback qalır — işçi DAYANMIR.</summary>
    private async Task<TimeSpan> ResolveIntervalAsync(CancellationToken ct)
    {
        if (_limits is null) return TickInterval;
        try
        {
            var minutes = await _limits
                .GetIntAsync(KompasOS.Core.Domain.Auth.TenantScope.Root,
                             KompasOS.Core.Domain.Policies.SystemLimitKey.WorkerAbsenceScanMinutes, ct)
                .ConfigureAwait(false);
            return minutes is > 0 and <= 1440 ? TimeSpan.FromMinutes(minutes) : TickInterval;
        }
        catch (Exception) { return TickInterval; }
    }

    private readonly DetectAbsencesUseCase _useCase;
    private readonly IConfigManager _config;
    private readonly ILogger<UnauthorizedAbsenceDetectionWorker> _log;
    private readonly KompasOS.Core.Domain.Policies.ISystemLimits? _limits;

    public UnauthorizedAbsenceDetectionWorker(
        DetectAbsencesUseCase useCase,
        IConfigManager config,
        ILogger<UnauthorizedAbsenceDetectionWorker> log,
        KompasOS.Core.Domain.Policies.ISystemLimits? limits = null)
    {
        _limits = limits;
        _useCase = useCase ?? throw new ArgumentNullException(nameof(useCase));
        _config = config ?? throw new ArgumentNullException(nameof(config));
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
                await RunAllTenantsAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "ABSENCE_DETECTION_TICK_FAILED — növbəti tikdə təkrar cəhd.");
            }

            try { await Task.Delay(await ResolveIntervalAsync(stoppingToken).ConfigureAwait(false), stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Bir tur — diaqnostika üçün ayrıca çağırıla bilər.</summary>
    /// <returns>İşarələnən sətir sayı.</returns>
    public async Task<int> RunAllTenantsAsync(CancellationToken ct = default)
    {
        var marked = 0;
        foreach (var tenantId in await LoadTenantsAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var n = await _useCase
                    .RunAsync(TenantScope.Create(tenantId), tenantId, ct).ConfigureAwait(false);
                if (n > 0)
                    _log.LogInformation(
                        "ABSENCE_DETECTED tenant={Tenant} marked={Count}", tenantId, n);
                marked += n;
            }
            catch (Exception ex)
            {
                // Bir kirayəçinin uğursuzluğu qalanlarını dayandırmır.
                _log.LogError(ex, "ABSENCE_DETECTION_TENANT_FAILED tenant={Tenant}", tenantId);
            }
        }

        return marked;
    }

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
