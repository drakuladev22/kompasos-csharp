using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Storage;

/// <summary>
/// Kvota xəbərdarlıqlarının müvəqqəti çıxışı — struktur jurnal.
///
/// <para>
/// <b>Niyə ayrıca Drive kanalı qurulmur:</b> tələb açıq deyir ki, mövcud bildiriş sistemi
/// istifadə olunmalıdır — əks halda admin bildirişləri iki fərqli yerdə axtarardı. Layihədə
/// in-app bildiriş portu hələ yoxdur (<c>Notifications</c> qovluğunda yalnız
/// <c>LogBasedOpsNotifiers</c> var), ona görə bu adapter EYNİ naxışı izləyir: hadisə
/// <c>app.log</c>-a struktur formatda düşür və in-app port hazır olanda YALNIZ bu sinif
/// dəyişdirilir — <see cref="DriveQuotaMonitor"/> toxunulmur.
/// </para>
///
/// <para>
/// Marşrutlaşdırma: bildiriş TENANT səviyyəsindədir; alıcı seçimi
/// <c>Permission.CanManageDriveConnection</c> flag-inə görə Root/CEO-yadır.
/// </para>
/// </summary>
public sealed class LogDriveQuotaNotifier : IDriveQuotaNotifier
{
    private readonly ILogger<LogDriveQuotaNotifier> _log;

    public LogDriveQuotaNotifier(ILogger<LogDriveQuotaNotifier> log) => _log = log;

    public Task NotifyAsync(
        Guid tenantId, string category, string titleAz, string bodyAz, bool isCritical, CancellationToken ct = default)
    {
        // Kritik bildiriş ERROR səviyyəsindədir: `app.log`-u izləyən alert qaydası onu
        // WARNING axınından ayıra bilsin deyə.
        if (isCritical)
            _log.LogError(
                "NOTIFY tenant={Tenant} category={Category} title={Title} body={Body} critical=true",
                tenantId, category, titleAz, bodyAz);
        else
            _log.LogWarning(
                "NOTIFY tenant={Tenant} category={Category} title={Title} body={Body} critical=false",
                tenantId, category, titleAz, bodyAz);

        return Task.CompletedTask;
    }
}
