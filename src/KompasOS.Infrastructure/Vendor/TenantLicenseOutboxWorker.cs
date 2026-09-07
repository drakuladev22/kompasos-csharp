using System;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Vendor;

/// <summary>
/// Çatdırılmamış lisenziya sifarişlərini təkrar cəhd edən fon işçisi.
///
/// <para>
/// <b>Niyə var.</b> Panel əməliyyatı iki yazıdan ibarətdir: vendor bazasında abunəlik və
/// müştərinin öz bazasında <c>kompasos.license_tenants</c>. İkincisi şəbəkədən asılıdır və
/// müştəri serveri həmin an sönülü ola bilər. Bu işçi olmasa sifariş növbədə ƏBƏDİ qalar,
/// operator isə «bloklandı» görüb arxayınlaşardı — halbuki müştəri işləməyə davam edirdi.
/// </para>
///
/// <para>
/// <b>Yalnız VENDOR maşınında işləyir.</b> Müştəri maşınında vendor DSN-i yoxdur və
/// <see cref="VendorDataSource"/> istisna atır. Belə halda işçi BİR DƏFƏ məlumat yazıb
/// SAKİTCƏ dayanır — hər turda eyni istisnanı loglamaq müştərinin jurnalını zibilləyər və
/// real problemləri gizlədərdi.
/// </para>
///
/// <para>
/// <b>Niyə 2 dəqiqə:</b> növbədəki sətrin özündə geometrik gecikmə var (SQL-də
/// <c>attempts</c>-a görə), ona görə turun tezliyi yalnız «ən erkən nə vaxt cəhd edilə
/// bilər» həddini müəyyən edir. Daha tez tur şəbəkəyə əlavə yük verir, daha gec tur isə
/// müştəri onlayn olandan sonra bloklamanı gecikdirir.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class TenantLicenseOutboxWorker : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(2);

    private readonly ITenantLicenseWriter _writer;
    private readonly ILogger<TenantLicenseOutboxWorker> _log;

    public TenantLicenseOutboxWorker(ITenantLicenseWriter writer, ILogger<TenantLicenseOutboxWorker> log)
    {
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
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
                var delivered = await _writer.DrainPendingAsync(stoppingToken).ConfigureAwait(false);
                if (delivered > 0)
                    _log.LogInformation("LICENSE_OUTBOX_TICK delivered={Delivered}", delivered);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (InvalidOperationException ex)
            {
                // Vendor DSN yoxdur → bu maşın vendor maşını deyil. Bir dəfə deyib DAYANIRIQ.
                _log.LogInformation(
                    "LICENSE_OUTBOX_DISABLED — vendor DB konfiqurasiya olunmayıb ({Reason}). " +
                    "Bu, müştəri maşınında gözlənilən haldır.", ex.Message);
                return;
            }
            catch (Exception ex)
            {
                // Keçici xəta — turu buraxırıq, işçi ölmür. Növbə cədvəldədir, itmir.
                _log.LogWarning(ex, "LICENSE_OUTBOX_TICK_FAILED — növbəti turda təkrar cəhd ediləcək.");
            }

            try { await Task.Delay(TickInterval, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }
}
