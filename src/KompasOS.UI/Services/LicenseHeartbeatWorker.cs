using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services;

/// <summary>
/// Lisenziya vəziyyətini dövri olaraq yeniləyən arxa-fon xidməti.
///
/// <para>
/// <b>NİYƏ DÖVRİ (bir dəfəlik açılış yoxlaması yetmir).</b> Kassa/kiosk maşını günlərlə
/// bağlanmadan işləyir. Yalnız açılışda yoxlasaydıq, lisenziya bitəndən sonra proqram
/// yenidən başladılana qədər — bəlkə həftələrlə — işləməyə davam edərdi. Eyni səbəbdən
/// güzəşt dövrünün BİTMƏSİ də real vaxtda görünməlidir.
/// </para>
///
/// <para>
/// <b>Dövr uzunluğu Root parametri DEYİL.</b> Root öz lisenziya yoxlamasının tezliyini
/// azalda bilsəydi (məs. 30 günə), tətbiqin özü qorumanı söndürmək üçün alət verərdi —
/// eyni fəlsəfə <c>LicenseStatus</c>-da da var: «güzəşt günləri Root parametri deyil,
/// çünki Root öz güzəştini uzada bilsəydi mexanizm mənasını itirərdi».
/// </para>
///
/// <para>
/// <b>Konkurrensiya:</b> tək <c>BackgroundService</c> dövrəsi, manual sap yoxdur. Bir dövrün
/// istisnası servisi ÖLDÜRMÜR — <c>NtpSyncWorker</c> / <c>OfflineBufferDrainService</c> ilə
/// eyni naxış (Python «arxa fon sapı heç vaxt ölməməlidir» dərsi).
/// </para>
/// </summary>
public sealed class LicenseHeartbeatWorker : BackgroundService
{
    /// <summary>
    /// Yoxlama tezliyi. <c>LicenseStatusUseCase.CacheDuration</c> 15 dəqiqədir, ona görə
    /// daha tez-tez soruşmaq DB-yə əlavə yük vermir (keş cavab verir), gec soruşmaq isə
    /// bitmə anını gecikdirər.
    /// </summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    /// <summary>
    /// İlk yoxlamaya qədər gözləmə. Açılışda DB hovuzu, config və pepper paralel qurulur —
    /// dərhal soruşsaq yoxlama sırf «hələ hazır deyil» səbəbindən uğursuz olar və istifadəçi
    /// səbəbsiz «vəziyyət oxunmadı» mətni görər.
    /// </summary>
    public static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(10);

    private readonly ILicenseGate _gate;
    private readonly ILogger<LicenseHeartbeatWorker> _log;

    public LicenseHeartbeatWorker(ILicenseGate gate, ILogger<LicenseHeartbeatWorker> log)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartupDelay, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _gate.RefreshAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // `LicenseGate.RefreshAsync` onsuz da öz istisnalarını udur; bu, son qatdır.
                _log.LogError(ex, "LICENSE_HEARTBEAT_CRASHED — növbəti dövrdə təkrar cəhd ediləcək.");
            }

            try
            {
                await Task.Delay(Interval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
        }
    }
}
