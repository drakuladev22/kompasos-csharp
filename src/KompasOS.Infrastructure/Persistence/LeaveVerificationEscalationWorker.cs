using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;   // TimeTrustLevel
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Persistence;

/// <summary>
/// SPEC bölmə 4 — STEP 2 TAYMAUT ESKALASİYASI (Python <c>_job_escalate_pending_returns</c>).
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="LeaveRequest.EscalateTimeout"/> tam yazılmışdı, lakin
/// produksiyada onu HEÇ KİM çağırmırdı — <c>grep</c> yalnız testləri tapırdı. Nəticələr
/// zəncirvari idi:
/// <list type="number">
///   <item><see cref="LeaveStatus.TimeoutEscalated"/> ƏLÇATMAZ vəziyyət idi;</item>
///   <item>ona görə <c>LeaveVerificationUseCase</c>-dəki <c>allowTimeoutOverride</c> qolu
///   HƏMİŞƏ <c>false</c> qalırdı — yəni kamera operatoru olmayanda HR_Admin/CEO təsdiq
///   edə BİLMİRDİ və işçinin açıq icazəsi ƏBƏDİ qalırdı (o, nə yeni icazə aça bilir,
///   nə şifti bağlaya bilir);</item>
///   <item><c>VERIFICATION_TIMEOUT_MINUTES</c> Root parametri heç yerdə oxunmurdu.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Niyə ayrıca işçi, ekran yükləməsi deyil:</b> eskalasiya ekranın açıq olmasından ASILI
/// OLMAMALIDIR — məhz «kamera operatoru yoxdur» halı üçün nəzərdə tutulub. Ekranda
/// hesablasaydıq, operator gəlmədikcə eskalasiya da baş verməzdi.
/// </para>
///
/// <para>
/// <b>Fail-closed saat:</b> <see cref="TimeTrustLevel.Untrusted"/> halında tur ATLANIR —
/// doğrulanmamış saatla «45 dəqiqə keçdi» qərarı səhv bildiriş və səhv icazə yolu açardı.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class LeaveVerificationEscalationWorker : BackgroundService
{
    /// <summary>Proqram açılışında DB və konfiqurasiya hazır olsun deyə qısa gecikmə.</summary>
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Tik 2 dəqiqədir: hədd 45 dəqiqədir, yəni eskalasiya ən çox 2 dəqiqə gecikir.
    /// Daha tez-tez sorğu DB-ni əbəs yükləyərdi, daha seyrək isə HR bildirişini gecikdirərdi.
    /// </summary>
    /// <summary>
    /// <b>FALLBACK</b> — həqiqi mənbə <c>system_limits.WORKER_LEAVE_ESCALATION_SCAN_MINUTES</c> (#82).
    /// Əvvəl bu dəyər <c>static readonly</c> idi: nə DI, nə konfiqurasiya ilə
    /// dəyişdirilə bilmirdi.
    /// </summary>
    private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(2);

    /// <summary>Root parametri oxuna bilməsə fallback qalır — işçi DAYANMIR.</summary>
    private async Task<TimeSpan> ResolveIntervalAsync(CancellationToken ct)
    {
        try
        {
            var minutes = await _limits
                .GetIntAsync(KompasOS.Core.Domain.Auth.TenantScope.Root,
                             KompasOS.Core.Domain.Policies.SystemLimitKey.WorkerLeaveEscalationScanMinutes, ct)
                .ConfigureAwait(false);
            return minutes is > 0 and <= 1440 ? TimeSpan.FromMinutes(minutes) : TickInterval;
        }
        catch (Exception) { return TickInterval; }
    }

    private readonly ILeaveRequestRepository _repo;
    private readonly ISystemLimits _limits;
    private readonly IServerClock _clock;
    private readonly IConfigManager _config;
    private readonly IDomainEventDispatcher _events;
    private readonly ILogger<LeaveVerificationEscalationWorker> _log;

    /// <summary>
    /// Eskalasiya işçinin hüquq vəziyyətini dəyişir (HR təsdiq edə bilən hala keçir) —
    /// audit sətri lazımdır. Opsionaldır ki, audit portu qoşulmayan quraşdırmada işçi
    /// bütövlükdə dayanmasın; fakt hər halda loga düşür.
    /// </summary>
    private readonly IAuditLog? _audit;

    public LeaveVerificationEscalationWorker(
        ILeaveRequestRepository repo,
        ISystemLimits limits,
        IServerClock clock,
        IConfigManager config,
        IDomainEventDispatcher events,
        ILogger<LeaveVerificationEscalationWorker> log,
        IAuditLog? audit = null)
    {
        _repo = repo ?? throw new ArgumentNullException(nameof(repo));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _audit = audit;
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
                _log.LogError(ex, "LEAVE_ESCALATION_TICK_FAILED — növbəti tikdə təkrar cəhd.");
            }

            try { await Task.Delay(await ResolveIntervalAsync(stoppingToken).ConfigureAwait(false), stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Bir eskalasiya turu. Test/diaqnostika üçün ayrıca çağırıla bilər.</summary>
    /// <returns>BU turda eskalasiya olunan sətir sayı.</returns>
    public async Task<int> RunOnceAsync(CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            _log.LogWarning("LEAVE_ESCALATION_SKIPPED — server saatı doğrulanmayıb.");
            return 0;
        }

        var escalated = 0;
        foreach (var tenantId in await LoadTenantsAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                escalated += await RunOneTenantAsync(tenantId, now, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Bir kirayəçinin uğursuzluğu qalanlarını dayandırmır.
                _log.LogError(ex, "LEAVE_ESCALATION_TENANT_FAILED tenant={Tenant}", tenantId);
            }
        }

        return escalated;
    }

    /// <summary>Bir kirayeci uzre tur — DB-siz test ucun aciqdir (tenant siyahisi DB teleb edir).</summary>
    internal async Task<int> RunOneTenantAsync(Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        var scope = TenantScope.Create(tenantId);

        // Qüsurlu (≤0) hədd SPEC defoltuna düşür: 0 hədd HƏR gözləyən sətri dərhal
        // eskalasiya edərdi — eyni normallaşdırma naxışı `NormalizeDualControlThreshold`-dadır.
        var timeout = await _limits
            .GetIntAsync(scope, SystemLimitKey.VerificationTimeoutMinutes, ct).ConfigureAwait(false);
        if (timeout <= 0) timeout = DefaultVerificationTimeoutMinutes;

        // Mağaza süzgəci YOXDUR: eskalasiya bütün tenant üzrədir (boş siyahı = hamısı).
        var pending = await _repo
            .ListPendingVerificationAsync(tenantId, Array.Empty<Guid>(), ct).ConfigureAwait(false);

        var escalated = 0;
        foreach (var request in pending)
        {
            ct.ThrowIfCancellationRequested();

            // `EscalateTimeout` özü idempotentdir: artıq eskalasiya olunmuş sətir `false`
            // qaytarır, yəni təkrar tur nə statusu, nə bildirişi ikiləşdirir.
            if (!request.EscalateTimeout(now, timeout)) continue;

            await _repo.SaveAsync(request, ct).ConfigureAwait(false);
            await _events.DispatchAllAsync(request.CollectEvents(), ct).ConfigureAwait(false);

            if (_audit is not null)
                await _audit.WriteAsync(
                    $"leave.step2.timeout_escalated:{request.Id}", request.EmployeeId, scope, ct)
                    .ConfigureAwait(false);

            escalated++;
        }

        if (escalated > 0)
            _log.LogInformation(
                "LEAVE_ESCALATION tenant={Tenant} timeout={Timeout} escalated={Count}",
                tenantId, timeout, escalated);

        return escalated;
    }

    /// <summary>
    /// SPEC defoltu — <see cref="DefaultLimits"/>-dəki <c>VERIFICATION_TIMEOUT_MINUTES</c>
    /// sətri ilə EYNİ rəqəm olmalıdır.
    /// </summary>
    public const int DefaultVerificationTimeoutMinutes = 45;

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
