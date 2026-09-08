using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Notifications;

/// <summary>#30 — bir turun nəticəsi (test oxuya bilsin deyə açıq tip).</summary>
public enum ReminderTickResult
{
    /// <summary>Bu gün artıq işlənib — ikinci tur buraxıldı.</summary>
    AlreadyRanToday = 0,

    /// <summary>Tur icra olundu (göndəriş sayı 0 da ola bilər — bugün mərhələ düşməyib).</summary>
    Ran = 1,

    /// <summary>Zəncir hazır deyil (jurnal cədvəli və ya görünüş yoxdur) — gün MÖHÜRLƏNMİR.</summary>
    Blocked = 2,
}

/// <summary>
/// #30 — ödəniş xatırlatmalarının GÜNDƏLİK planlayıcısı.
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="PaymentRemindersUseCase"/>, göndərici zənciri və
/// idempotentlik jurnalı mövcud idi, lakin <c>RunAsync</c>-i çağıran HEÇ NƏ yox idi —
/// yəni bütün modul yalnız testlərdə işləyirdi. CLAUDE.md §10 bunu «planlayıcı QƏSDƏN
/// yazılmayıb» kimi qeyd edirdi, çünki müştəri siyahısının mənbəyi
/// (<see cref="ITenantBillingSource"/>) yox idi: yarımçıq axını işə salmaq «göndərildi»
/// illüziyası yaradardı. Mənbə yazıldıqdan sonra o səbəb qalxdı.
/// </para>
///
/// <para>
/// <b>GÜNDƏ BİR DƏFƏ, tik isə 6 saatlıq:</b> proqram gün ərzində açılıb-bağlanırsa
/// xatırlatma itməməlidir. Eyni gün üçün ikinci tur işə düşmür — mərhələ idempotentliyi
/// <c>payment_reminders_log</c>-dadır, lakin ona hər 6 saatdan bir sorğu göndərmək
/// mənasız yükdür.
/// </para>
///
/// <para>
/// <b>ZƏNCİR HAZIR DEYİLSƏ GÜN MÖHÜRLƏNMİR:</b> jurnal cədvəli (miqrasiya 003) tətbiq
/// edilməyibsə anbar açıq <see cref="NotSupportedException"/> atır. Belə halda günü
/// «işləndi» saysaydıq, miqrasiya səhər tətbiq ediləndə həmin günün xatırlatmaları
/// ƏBƏDİ İTƏRDİ — növbəti tur yalnız sabahı görərdi.
/// </para>
/// </summary>
public sealed class PaymentReminderWorker : BackgroundService
{
    /// <summary>
    /// Açılışda gözləmə — DI, konfiqurasiya və bağlantı hovuzu otursun. Xatırlatma
    /// gecikməyə DÖZÜMLÜdür (gün ərzində istənilən vaxt getməsi eyni mənadadır), ona görə
    /// açılışın ilk dəqiqələrini yükləməyin mənası yoxdur.
    /// </summary>
    internal static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Tik. <b>Root parametri DEYİL</b>: xatırlatma cədvəlinin ÖZÜ Root parametridir
    /// (<c>LICENSE_PAYMENT_REMINDER_OFFSET_DAYS</c>); bu isə yalnız «proqram açıq olanda
    /// günü tuta bilim» mexanizmidir. İkisini bir parametrə yığmaq iki fərqli anlayışı
    /// qarışdırardı.
    /// </summary>
    internal static readonly TimeSpan TickInterval = TimeSpan.FromHours(6);

    private readonly PaymentRemindersUseCase _reminders;
    private readonly ITenantBillingSource _billing;
    private readonly IServerClock _clock;
    private readonly ILogger<PaymentReminderWorker> _log;

    /// <summary>Son icra olunan gün (UTC) — «gündə bir dəfə» qaydasının daşıyıcısı.</summary>
    private DateOnly? _lastRunDay;

    /// <summary>Bloklanma səbəbi bir dəfə WARNING kimi yazılır, sonra DEBUG-a düşür.</summary>
    private bool _blockedLogged;

    public PaymentReminderWorker(
        PaymentRemindersUseCase reminders,
        ITenantBillingSource billing,
        IServerClock clock,
        ILogger<PaymentReminderWorker> log)
    {
        _reminders = reminders ?? throw new ArgumentNullException(nameof(reminders));
        _billing = billing ?? throw new ArgumentNullException(nameof(billing));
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
                _log.LogWarning(ex, "REMINDER_TICK_FAILED — növbəti tikdə təkrar cəhd ediləcək.");
            }

            try { await Task.Delay(TickInterval, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Bir tik. <c>internal</c> — test onu birbaşa çağıra bilsin deyə.</summary>
    internal async Task<ReminderTickResult> RunOnceAsync(CancellationToken ct)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (_lastRunDay == today) return ReminderTickResult.AlreadyRanToday;

        try
        {
            // Root scope: xatırlatma sahibkarın (vendor) əməliyyatıdır və müştəri
            // siyahısını bütövlükdə görməlidir — tenant süzgəci burada axını bir sətrə
            // daraldardı.
            var tenants = await _billing.ListAsync(TenantScope.Root, ct).ConfigureAwait(false);
            var run = await _reminders.RunAsync(tenants, now, ct).ConfigureAwait(false);

            _lastRunDay = today;
            _blockedLogged = false;

            _log.LogInformation(
                "reminder.run day={Day:yyyy-MM-dd} candidates={Candidates} sent={Sent} skipped={Skipped} failed={Failed}",
                today, tenants.Count, run.SentCount, run.SkippedAlreadySent, run.Failed.Count);

            return ReminderTickResult.Ran;
        }
        catch (NotSupportedException ex)
        {
            // Sxem hazır deyil. Gün MÖHÜRLƏNMİR — miqrasiya tətbiq ediləndə eyni gün
            // içində növbəti tik işi tamamlayacaq.
            if (!_blockedLogged)
            {
                _blockedLogged = true;
                _log.LogWarning(
                    "REMINDER_CHAIN_NOT_READY — {Reason} Xatırlatmalar GÖNDƏRİLMƏDİ.",
                    ex.Message);
            }
            else
            {
                _log.LogDebug("REMINDER_CHAIN_NOT_READY (təkrar) — {Reason}", ex.Message);
            }

            return ReminderTickResult.Blocked;
        }
    }
}
