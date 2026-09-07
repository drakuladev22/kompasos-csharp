using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.AnnualLeave;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Persistence;

/// <summary>
/// FAZA 6 — illik məzuniyyət balans sətirlərini AÇAN proses.
///
/// <para>
/// <b>Nə sınmışdı (bu sessiyada mənim buraxdığım boşluq):</b>
/// <c>AnnualLeaveEntitlementService.ComputeCarryOverAsync</c> köçürməni hesablayırdı,
/// lakin nəticəni HEÇ KİM yazmırdı. Praktiki nəticəsi ikiqat idi:
/// <list type="number">
///   <item>il dönümündə istifadə edilməmiş günlər növbəti ilə KEÇMİRDİ;</item>
///   <item>yeni ildə balans sətri ümumiyyətlə yaranmırdı, yəni HR ekranı «hüquq sətri
///   açılmayıb» göstərir və hər təsdiq «balans çatmır» ilə düşürdü.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Niyə «sətri olmayanı tap» forması, «1 yanvarda hamıya yaz» deyil:</b> eyni proses
/// İKİ halı birdən həll edir — il dönümü (1 yanvar: hamının sətri yoxdur) və İL ORTASINDA
/// işə düşən yeni işçi. Təqvimə bağlı tək-atışlıq iş ikincisini əldən verərdi və yeni işçi
/// ilin sonuna qədər məzuniyyət götürə bilməzdi.
/// </para>
///
/// <para>
/// <b>Mövcud sətrə TOXUNMUR</b> (<c>ON CONFLICT DO NOTHING</c>): təkrar icra köçürməni iki
/// dəfə əlavə etmir və HR-in əl ilə etdiyi düzəlişi silmir.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AnnualLeaveProvisioningWorker : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(3);

    /// <summary>
    /// Gündə bir dəfədən tez-tez lazım deyil, lakin tik qısadır ki, 1 yanvar gecəsi
    /// açılan proqram günün əvvəlində provisioning etsin.
    /// </summary>
    /// <summary>
    /// <b>FALLBACK</b> — həqiqi mənbə <c>system_limits.WORKER_ANNUAL_LEAVE_SCAN_MINUTES</c> (#82).
    /// Əvvəl bu dəyər <c>static readonly</c> idi: nə DI, nə konfiqurasiya ilə
    /// dəyişdirilə bilmirdi.
    /// </summary>
    private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(30);

    /// <summary>Root parametri oxuna bilməsə fallback qalır — işçi DAYANMIR.</summary>
    private async Task<TimeSpan> ResolveIntervalAsync(CancellationToken ct)
    {
        if (_limits is null) return TickInterval;
        try
        {
            var minutes = await _limits
                .GetIntAsync(KompasOS.Core.Domain.Auth.TenantScope.Root,
                             KompasOS.Core.Domain.Policies.SystemLimitKey.WorkerAnnualLeaveScanMinutes, ct)
                .ConfigureAwait(false);
            return minutes is > 0 and <= 1440 ? TimeSpan.FromMinutes(minutes) : TickInterval;
        }
        catch (Exception) { return TickInterval; }
    }

    /// <summary>Bir turda emal olunan maksimum işçi — böyük şəbəkədə tur uzun sürməsin.</summary>
    private const int BatchSize = 200;

    private readonly AnnualLeaveEntitlementService _entitlements;
    private readonly IAnnualLeaveRepository _repo;
    private readonly IConfigManager _config;
    private readonly IServerClock _clock;

    /// <summary>
    /// Köçürmənin yandırılması AUDİT hadisəsidir (işçinin hüququ silinir). Opsionaldır ki,
    /// audit portu qoşulmayan quraşdırmada provisioning bütövlükdə dayanmasın — lakin
    /// yandırma faktı hər halda loga düşür.
    /// </summary>
    private readonly IAuditLog? _audit;
    private readonly ILogger<AnnualLeaveProvisioningWorker> _log;
    private readonly KompasOS.Core.Domain.Policies.ISystemLimits? _limits;

    private readonly Dictionary<Guid, DateOnly> _lastRunOn = new();

    public AnnualLeaveProvisioningWorker(
        AnnualLeaveEntitlementService entitlements,
        IAnnualLeaveRepository repo,
        IConfigManager config,
        IServerClock clock,
        ILogger<AnnualLeaveProvisioningWorker> log,
        IAuditLog? audit = null,
        KompasOS.Core.Domain.Policies.ISystemLimits? limits = null)
    {
        _entitlements = entitlements ?? throw new ArgumentNullException(nameof(entitlements));
        _repo = repo ?? throw new ArgumentNullException(nameof(repo));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _audit = audit;
        _limits = limits;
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
                _log.LogError(ex, "ANNUAL_LEAVE_PROVISION_TICK_FAILED — növbəti tikdə təkrar cəhd.");
            }

            try { await Task.Delay(await ResolveIntervalAsync(stoppingToken).ConfigureAwait(false), stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Bir provisioning turu. Test/diaqnostika üçün ayrıca çağırıla bilər.</summary>
    /// <returns>Açılan YENİ sətir sayı.</returns>
    public async Task<int> RunDueTenantsAsync(CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            // İL nömrəsi buradan gəlir — doğrulanmamış saat balansı SƏHV İLƏ açardı və
            // işçinin cari il hüququ görünməz qalardı.
            _log.LogWarning("ANNUAL_LEAVE_PROVISION_SKIPPED — server saatı doğrulanmayıb.");
            return 0;
        }

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var year = today.Year;
        var created = 0;

        foreach (var tenantId in await LoadTenantsAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();

            if (_lastRunOn.TryGetValue(tenantId, out var last) && last == today) continue;

            try
            {
                // «İSTİFADƏ ET YA İTİR» — provisioning-dən ƏVVƏL. Sıra vacibdir: köçürmə
                // əvvəlki ilin sətrindən hesablandığı üçün yanmamış qalıq növbəti ilə
                // KÖÇÜRÜLƏRDİ və qayda heç vaxt işləməzdi. Yandırma keçən ilin sətrinə
                // tətbiq olunur (`year - 1`), çünki son tarix HƏMİN köçürməyə aiddir.
                await ExpireCarryoverAsync(tenantId, year, today, ct).ConfigureAwait(false);

                created += await RunOneAsync(tenantId, year, ct).ConfigureAwait(false);
                _lastRunOn[tenantId] = today;
            }
            catch (Exception ex)
            {
                // Bir kirayəçinin uğursuzluğu qalanlarını dayandırmır; `_lastRunOn`
                // yazılmır → növbəti tikdə təkrar cəhd.
                _log.LogError(ex, "ANNUAL_LEAVE_PROVISION_TENANT_FAILED tenant={Tenant}", tenantId);
            }
        }

        return created;
    }

    /// <summary>
    /// Son tarixi keçmiş köçürməni yandırır. Xəta axını DAYANDIRMIR, lakin sükutla da
    /// keçmir — provisioning yandırmadan da faydalıdır (yeni işçinin sətri açılır).
    /// </summary>
    private async Task ExpireCarryoverAsync(Guid tenantId, int year, DateOnly today, CancellationToken ct)
    {
        try
        {
            var scope = TenantScope.Create(tenantId);
            var rows = await _entitlements
                .ExpireCarryoverAsync(scope, tenantId, year, today, ct).ConfigureAwait(false);

            if (rows > 0)
            {
                _log.LogInformation(
                    "ANNUAL_LEAVE_CARRYOVER_EXPIRED tenant={Tenant} year={Year} rows={Rows}",
                    tenantId, year, rows);

                if (_audit is not null)
                    await _audit.WriteAsync(
                        $"annual.carryover.expired:{rows}", null, TenantScope.Create(tenantId), ct)
                        .ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "ANNUAL_LEAVE_CARRYOVER_EXPIRE_FAILED tenant={Tenant}", tenantId);
        }
    }

    private async Task<int> RunOneAsync(Guid tenantId, int year, CancellationToken ct)
    {
        var scope = TenantScope.Create(tenantId);
        var missing = await _repo
            .ListEmployeesMissingBalanceAsync(tenantId, year, BatchSize, ct).ConfigureAwait(false);

        if (missing.Count == 0) return 0;

        var created = 0;
        foreach (var (employeeId, hireDate) in missing)
        {
            ct.ThrowIfCancellationRequested();

            var result = await _entitlements
                .ProvisionYearAsync(scope, tenantId, employeeId, year, hireDate, ct)
                .ConfigureAwait(false);

            if (result.Created) created++;
        }

        _log.LogInformation(
            "ANNUAL_LEAVE_PROVISION tenant={Tenant} year={Year} missing={Missing} created={Created}",
            tenantId, year, missing.Count, created);

        // Partiya doludursa qalıq VAR — növbəti tur davam edir. `_lastRunOn` yazılır,
        // yəni qalıq sabaha qalır: provisioning təcili deyil (məzuniyyət təsdiqi
        // onsuz da fail-closed davranır və HR səbəbi ekranda görür).
        return created;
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
