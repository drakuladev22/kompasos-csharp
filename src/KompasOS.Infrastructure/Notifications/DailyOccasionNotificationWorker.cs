using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Notifications;

/// <summary>
/// Gündəlik «hadisəsiz» bildirişlər: ad günü və sabahkı bayram.
///
/// <para>
/// <b>Niyə yazıldı (sahibin sualı, 2026-09-27):</b> «bayram, ad günü bildirişləri
/// notifications-a düşür?» — düşmürdü. Ad günü yalnız kabinetdəki kartda görünürdü,
/// bayram isə heç yerdə elan olunmurdu. Bunların domen hadisəsi YOXDUR (heç kim heç nə
/// etmir — sadəcə təqvim günü gəlir), ona görə dövri işçi lazımdır.
/// </para>
///
/// <para>
/// <b>Kim nə alır:</b> ad günü sahibi — təbrik; onun filialının həmkarları — xatırlatma
/// (bütün şirkətə getsəydi 200 nəfərlik şəbəkədə hər gün bir neçə yad adın zəngi olardı);
/// bayramdan bir gün əvvəl — hamı.
/// </para>
///
/// <para>
/// <b>Təkrarsızlıq İKİ qatdadır:</b> proses daxilində kirayəçi başına sonuncu gün
/// (<see cref="_lastRunOn"/>), kompüterlər arasında isə yazıcının <c>onceSince</c> rejimi —
/// proqram şəbəkədə bir neçə kompüterdə açıqdır və hər biri eyni günü emal edir.
/// </para>
///
/// <para>
/// <b>«Bu gün» yerli təqvim günüdür</b> (server UTC vaxtının bu kompüterin qurşağına
/// çevrilməsi): ad günü və bayram insanın təqvimindədir — UTC gecə yarısı Bakıda səhər
/// 04:00-dır və təbrik bir gün gec/tez gələrdi.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DailyOccasionNotificationWorker : BackgroundService
{
    /// <summary>Açılışda gözləmə — DI/konfiqurasiya və login qurulsun.</summary>
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Tik — «bu gün emal olundumu» yoxlaması. Gün dəyişəndə (proqram gecə açıq qalanda)
    /// təbrik ən çox bu qədər gecikir. Root parametri DEYİL: biznes mənası yoxdur,
    /// yalnız gün sərhədinin tutulma dəqiqliyidir və gündə bir yazı ilə nəticələnir.
    /// </summary>
    private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(30);

    private readonly IBirthdayDirectory _birthdays;
    private readonly IHolidayCalendarWriter _holidays;
    private readonly INotificationWriter _writer;
    private readonly IConfigManager _config;
    private readonly IServerClock _clock;
    private readonly ILogger<DailyOccasionNotificationWorker> _log;

    /// <summary>Kirayəçi başına sonuncu uğurlu emal günü.</summary>
    private readonly Dictionary<Guid, DateOnly> _lastRunOn = new();

    public DailyOccasionNotificationWorker(
        IBirthdayDirectory birthdays,
        IHolidayCalendarWriter holidays,
        INotificationWriter writer,
        IConfigManager config,
        IServerClock clock,
        ILogger<DailyOccasionNotificationWorker> log)
    {
        _birthdays = birthdays ?? throw new ArgumentNullException(nameof(birthdays));
        _holidays = holidays ?? throw new ArgumentNullException(nameof(holidays));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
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
                var tenants = await LoadTenantsAsync(stoppingToken).ConfigureAwait(false);
                await RunDueTenantsAsync(tenants, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "DAILY_OCCASION_TICK_FAILED — növbəti tikdə təkrar cəhd.");
            }

            try { await Task.Delay(TickInterval, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>
    /// Bu gün hələ emal olunmamış kirayəçilər. Test/diaqnostika üçün ayrıca çağırıla bilər.
    /// </summary>
    /// <returns>Kirayəçi başına yazılan bildiriş sayı.</returns>
    public async Task<IReadOnlyDictionary<Guid, int>> RunDueTenantsAsync(
        IReadOnlyCollection<Guid> tenants, CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            // Gün sərhədi saata bağlıdır — doğrulanmamış saatla təbrik səhv günə düşərdi.
            _log.LogWarning("DAILY_OCCASION_SKIPPED — server saatı doğrulanmayıb.");
            return new Dictionary<Guid, int>();
        }

        var local = now.ToLocalTime();
        var today = DateOnly.FromDateTime(local.DateTime);
        // Yerli günün başlanğıcı — «bu gün artıq yazılıbmı» sərhədi (bütün kompüterlər üçün eyni gün).
        var dayStart = new DateTimeOffset(local.Date, local.Offset);

        var written = new Dictionary<Guid, int>();
        foreach (var tenantId in tenants)
        {
            ct.ThrowIfCancellationRequested();
            if (_lastRunOn.TryGetValue(tenantId, out var last) && last == today) continue;

            try
            {
                var scope = TenantScope.Create(tenantId);
                var count = await NotifyBirthdaysAsync(scope, today, dayStart, ct).ConfigureAwait(false)
                          + await NotifyHolidayTomorrowAsync(scope, today, dayStart, ct).ConfigureAwait(false);
                _lastRunOn[tenantId] = today;
                written[tenantId] = count;
                if (count > 0)
                    _log.LogInformation("DAILY_OCCASION tenant={Tenant} day={Day} written={Count}", tenantId, today, count);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Bir kirayəçinin uğursuzluğu qalanlarını DAYANDIRMIR; gün yazılmır — təkrar cəhd.
                _log.LogError(ex, "DAILY_OCCASION_TENANT_FAILED tenant={Tenant}", tenantId);
            }
        }
        return written;
    }

    private async Task<int> NotifyBirthdaysAsync(
        TenantScope scope, DateOnly today, DateTimeOffset dayStart, CancellationToken ct)
    {
        // Pəncərə bir gün irəli açılır, qərar isə DaysUntil == 0-dadır: uzun olmayan ildə
        // 29 fevral ad günü 28 fevralda qeyd olunur (BirthdayCalendar qaydası) və 229 açarı
        // 228–228 pəncərəsinə düşməzdi.
        var window = BirthdayCalendar.WindowFor(today, 1);
        var rows = await _birthdays.ListInWindowAsync(scope, window, ct).ConfigureAwait(false);

        var count = 0;
        foreach (var b in rows.Where(b => BirthdayCalendar.DaysUntil(today, b.Month, b.Day) == 0))
        {
            count += await _writer.WriteAsync(scope, b.EmployeeId,
                DomainEventNotifications.BirthdayForCelebrant(b.FullName), ct, onceSince: dayStart).ConfigureAwait(false);

            // Filialı olmayan işçinin «həmkarları» bütün şirkət olardı — yalnız özü alır.
            if (b.StoreId is Guid store)
                count += await _writer.WriteToActiveEmployeesAsync(scope, new[] { store }, b.EmployeeId,
                    DomainEventNotifications.BirthdayForColleagues(b.FullName), ct, onceSince: dayStart)
                    .ConfigureAwait(false);
        }
        return count;
    }

    private async Task<int> NotifyHolidayTomorrowAsync(
        TenantScope scope, DateOnly today, DateTimeOffset dayStart, CancellationToken ct)
    {
        var tomorrow = today.AddDays(1);
        var year = await _holidays.ListYearAsync(scope, tomorrow.Year, ct).ConfigureAwait(false);
        var holiday = year.FirstOrDefault(h => h.Date == tomorrow);
        if (holiday is null) return 0;

        return await _writer.WriteToActiveEmployeesAsync(scope, storeIds: null, exceptEmployeeId: null,
            DomainEventNotifications.HolidayTomorrow(holiday.TitleAz, holiday.Date), ct, onceSince: dayStart)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Bu bazadakı kirayəçilər — <c>ExceptionDetectionWorker</c> ilə eyni mənbə
    /// (<c>vendor.tenants</c> RLS ilə yalnız master-a açıqdır).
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
