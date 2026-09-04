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
    private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(30);

    /// <summary>Bir turda emal olunan maksimum işçi — böyük şəbəkədə tur uzun sürməsin.</summary>
    private const int BatchSize = 200;

    private readonly AnnualLeaveEntitlementService _entitlements;
    private readonly IAnnualLeaveRepository _repo;
    private readonly IConfigManager _config;
    private readonly IServerClock _clock;
    private readonly ILogger<AnnualLeaveProvisioningWorker> _log;

    private readonly Dictionary<Guid, DateOnly> _lastRunOn = new();

    public AnnualLeaveProvisioningWorker(
        AnnualLeaveEntitlementService entitlements,
        IAnnualLeaveRepository repo,
        IConfigManager config,
        IServerClock clock,
        ILogger<AnnualLeaveProvisioningWorker> log)
    {
        _entitlements = entitlements ?? throw new ArgumentNullException(nameof(entitlements));
        _repo = repo ?? throw new ArgumentNullException(nameof(repo));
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
                _log.LogError(ex, "ANNUAL_LEAVE_PROVISION_TICK_FAILED — növbəti tikdə təkrar cəhd.");
            }

            try { await Task.Delay(TickInterval, stoppingToken).ConfigureAwait(false); }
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
