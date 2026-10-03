using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Backup;

/// <summary>
/// GECƏ NÜSXƏSİNİN PLANLAYICISI — hər açıq KompasOS-da işləyir, nüsxəni qovluğa çıxışı olan
/// İLK kompüter götürür.
///
/// <para>
/// <b>Niyə mövcud gecə planlayıcısı (<c>NightlyJobWorker</c>) deyil:</b> o, işi lease-i ilk
/// tutan kompüterə verir. Həmin kompüter nüsxə qovluğunu görmürsə (qovluq ofis serverindədir,
/// kassa kompüteri ona çıxış tapmır), gün İTİRDİ. Burada qovluğu görməyən kompüter ümumiyyətlə
/// cəhd etmir; «yalnız biri» zəmanəti isə mühərrikin bazadakı məsləhət kilidindədir.
/// </para>
///
/// <para>
/// <b>Qaçırılmış gecə:</b> mağaza kompüterləri 03:00-da sönülüdür. Yuva qaydası
/// (<see cref="BackupSchedule.IsNightlyDue"/>) səhər ilk açılan uyğun kompüterə buraxılmış
/// nüsxəni götürdürür.
/// </para>
///
/// <para>
/// <b>Səssiz uğursuzluq YOXDUR:</b> nüsxə alınmadısa (və ya 26 saatdan çoxdur heç bir kompüter
/// qovluğa çata bilmir) <c>can_manage_backups</c> sahiblərinə bildiriş gedir — gündə bir dəfə
/// (şəbəkədə bir neçə kompüter eyni problemi eyni anda görür).
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class BackupSchedulerWorker : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);

    /// <summary>FALLBACK — həqiqi mənbə <c>system_limits.SCHEDULER_POLL_INTERVAL_MINUTES</c>.</summary>
    private const int DefaultPollMinutes = 15;

    /// <summary>FALLBACK — həqiqi mənbə <c>system_limits.SCHEDULER_NIGHTLY_HOUR</c>.</summary>
    private const int DefaultNightlyHour = 3;

    public const string CategoryBackup = "BACKUP";

    private readonly TenantBackupService _backups;
    private readonly INotificationWriter _notifications;
    private readonly IConfigManager _config;
    private readonly IServerClock _clock;
    private readonly ILogger<BackupSchedulerWorker> _log;
    private readonly ISystemLimits? _limits;
    /// <summary>Drive-a ikinci nüsxə turu — opsional (Drive-sız quraşdırma).</summary>
    private readonly IBackupDriveCopy? _driveCopy;

    public BackupSchedulerWorker(
        TenantBackupService backups,
        INotificationWriter notifications,
        IConfigManager config,
        IServerClock clock,
        ILogger<BackupSchedulerWorker> log,
        ISystemLimits? limits = null,
        IBackupDriveCopy? driveCopy = null)
    {
        _backups = backups ?? throw new ArgumentNullException(nameof(backups));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _limits = limits;
        _driveCopy = driveCopy;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(StartupDelay, stoppingToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                foreach (var tenantId in await LoadTenantsAsync(stoppingToken).ConfigureAwait(false))
                {
                    var scope = TenantScope.Create(tenantId);
                    await RunTenantAsync(scope, stoppingToken).ConfigureAwait(false);
                    // Yeni nüsxə olmasa da: uğursuz yükləmə növbəti turda belə təkrarlanır.
                    await CopyToDriveAsync(scope, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "BACKUP_SCHEDULER_TICK_FAILED — növbəti tikdə təkrar cəhd.");
            }

            try { await Task.Delay(await PollIntervalAsync(stoppingToken).ConfigureAwait(false), stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Bir şirkət üçün bir tur — diaqnostika üçün ayrıca çağırıla bilər.</summary>
    public async Task<BackupRecord?> RunTenantAsync(TenantScope scope, CancellationToken ct)
    {
        BackupSettings? settings;
        try
        {
            settings = await _backups.GetSettingsAsync(scope, ct).ConfigureAwait(false);
        }
        catch (BackupException ex)
        {
            // Miqrasiya tətbiq olunmayıb — hər tikdə səs-küy yox, jurnalda bir sətir.
            _log.LogDebug(ex, "BACKUP_SCHEDULER_NOT_READY tenant={Tenant}", scope.TenantId);
            return null;
        }
        if (settings is null) return null;

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted) return null;

        var hour = await IntLimitAsync(scope, SystemLimitKey.SchedulerNightlyHour, DefaultNightlyHour, ct).ConfigureAwait(false);
        var offset = TimeZoneInfo.Local.GetUtcOffset(now);
        if (!BackupSchedule.IsNightlyDue(now, offset, hour, settings.LastSuccessAt)) return null;

        var dayStart = new DateTimeOffset(now.ToOffset(offset).Date, offset);
        var probe = await _backups.ProbeFolderAsync(settings.FolderPath, scope.TenantId, ct).ConfigureAwait(false);
        if (!probe.IsWritable)
        {
            // Bu kompüter qovluğu görmür — başqası görə bilər. Yalnız nüsxə KÖHNƏLƏNDƏ xəbər
            // verilir: kassa kompüterinin serverə çıxışı olmaması özlüyündə problem deyil.
            if (BackupSchedule.IsStale(now, settings.LastSuccessAt))
                await NotifyAsync(scope, new NotificationContent(CategoryBackup,
                    "Ehtiyat nüsxə alınmır",
                    $"Son uğurlu nüsxə: {Describe(settings.LastSuccessAt)}. Qovluq bu kompüterdən əlçatan deyil " +
                    $"({settings.FolderPath}): {probe.Problem}. «Ehtiyat Nüsxə» bölməsinə baxın.",
                    IsCritical: true), dayStart, ct).ConfigureAwait(false);
            return null;
        }

        try
        {
            var slot = BackupSchedule.CurrentSlot(now, offset, hour);
            return await _backups.CreateNightlyIfDueAsync(scope, slot, ct).ConfigureAwait(false);
        }
        catch (BackupAlreadyRunningException)
        {
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogError(ex, "BACKUP_NIGHTLY_FAILED tenant={Tenant}", scope.TenantId);
            await NotifyAsync(scope, new NotificationContent(CategoryBackup,
                "Ehtiyat nüsxə alınmadı",
                $"Səbəb: {ex.Message} Son uğurlu nüsxə: {Describe(settings.LastSuccessAt)}. «Ehtiyat Nüsxə» bölməsinə baxın.",
                IsCritical: true), dayStart, ct).ConfigureAwait(false);
            return null;
        }
    }

    /// <summary>
    /// Drive-a ikinci nüsxə turu + «Drive-da təzə nüsxə yoxdur» bildirişi (gündə bir dəfə).
    /// İstisna atmır — Drive xətası gecə işçisinin digər şirkətlərini dayandırmamalıdır.
    /// </summary>
    public async Task<BackupDriveTourResult?> CopyToDriveAsync(TenantScope scope, CancellationToken ct)
    {
        if (_driveCopy is null) return null;
        try
        {
            var result = await _driveCopy.UploadPendingAsync(scope, ct).ConfigureAwait(false);
            if (result.Overdue is { } overdue)
            {
                var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
                var offset = TimeZoneInfo.Local.GetUtcOffset(now);
                var dayStart = new DateTimeOffset(now.ToOffset(offset).Date, offset);
                await NotifyAsync(scope, new NotificationContent(CategoryBackup,
                    "Ehtiyat nüsxə Drive-a yüklənmir",
                    $"Drive-da təzə nüsxə yoxdur — {Describe(overdue.OldestPendingCreatedAt)} nüsxəsindən bəri yükləmə alınmır. " +
                    $"Səbəb: {overdue.LastError ?? "naməlum"}. «Ehtiyat Nüsxə» bölməsinə baxın.",
                    IsCritical: true), dayStart, ct).ConfigureAwait(false);
            }
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "BACKUP_DRIVE_TOUR_FAILED tenant={Tenant}", scope.TenantId);
            return null;
        }
    }

    private async Task NotifyAsync(TenantScope scope, NotificationContent content, DateTimeOffset dayStart, CancellationToken ct)
    {
        try
        {
            await _notifications.WriteToPermissionHoldersAsync(
                scope, Permission.CanManageBackups, subjectEmployeeId: null, storeId: null, content, ct, onceSince: dayStart)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "BACKUP_ALERT_NOT_SENT tenant={Tenant}", scope.TenantId);
        }
    }

    private static string Describe(DateTimeOffset? at) =>
        at is DateTimeOffset t ? t.ToLocalTime().ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture) : "heç vaxt";

    private async Task<TimeSpan> PollIntervalAsync(CancellationToken ct)
    {
        var minutes = await IntLimitAsync(TenantScope.Root, SystemLimitKey.SchedulerPollIntervalMinutes, DefaultPollMinutes, ct)
            .ConfigureAwait(false);
        return TimeSpan.FromMinutes(minutes is > 0 and <= 1440 ? minutes : DefaultPollMinutes);
    }

    private async Task<int> IntLimitAsync(TenantScope scope, SystemLimitKey key, int fallback, CancellationToken ct)
    {
        if (_limits is null) return fallback;
        try { return await _limits.GetIntAsync(scope, key, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogDebug(ex, "BACKUP_SCHEDULER_LIMIT_FALLBACK key={Key}", key);
            return fallback;
        }
    }

    /// <summary>
    /// Bu bazadakı şirkətlər — <c>ExceptionDetectionWorker</c> ilə eyni mənbə. Quraşdırması
    /// olmayan şirkət <see cref="RunTenantAsync"/>-da bir sorğu ilə keçilir.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> LoadTenantsAsync(CancellationToken ct)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return Array.Empty<Guid>();

        await using var session = await src.OpenScopedAsync(TenantScope.Root, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "SELECT DISTINCT tenant_id FROM kompasos.employees WHERE is_active = TRUE", session.Connection);
        var ids = new List<Guid>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) ids.Add(r.GetGuid(0));
        return ids;
    }
}
