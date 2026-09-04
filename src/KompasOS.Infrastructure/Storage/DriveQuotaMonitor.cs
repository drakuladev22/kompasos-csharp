using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Storage;

// `QuotaCheckResult` Core-a köçürüldü (`Domain/Storage/StorageValueObjects.cs`): onu
// `IDriveScope.CheckQuotaAsync` portu qaytarır və port Infrastructure tipinə istinad edə bilməz.

/// <summary>Kvota monitorunun tənzimlənən dəyərləri.</summary>
public sealed record DriveQuotaOptions
{
    /// <summary>Bu nisbətə çatanda xəbərdarlıq göndərilir. Hədd müəssisənin planından asılıdır:
    /// 15 GB-lıq pulsuz hesabda 90% bir neçə günlük ehtiyat, 2 TB-lıq planda isə aylarca.</summary>
    public double WarningThreshold { get; init; } = 0.90;

    /// <summary>
    /// Təkrar xəbərdarlıq arasındakı minimum müddət.
    /// <para>
    /// <b>Niyə lazımdır:</b> job gündəlik işləyir və sadə «90%-i keçib?» yoxlaması hər gün eyni
    /// bildirişi göndərərdi — admin onları oxumağı dayandırardı (alarm yorğunluğu).
    /// </para>
    /// </summary>
    public TimeSpan WarningCooldown { get; init; } = TimeSpan.FromDays(7);
}

/// <summary>
/// Python `storage/quota_monitor.py` portu — aktiv bağlantının kvotasını yoxlayır və lazım
/// olduqda xəbərdarlıq edir.
///
/// <para>
/// Tələb: «Arxa planda dövri bir job aktiv Drive connection-un kvotasını yoxlayır. 90%-ə çatanda
/// Root/CEO-ya xəbərdarlıq göndərilir... Kvota 100%-ə çatarsa status avtomatik QUOTA_EXCEEDED
/// olur.»
/// </para>
/// </summary>
public sealed class DriveQuotaMonitor
{
    private readonly IDriveConnectionRepository _repository;
    private readonly IDriveProviderFactory _factory;
    private readonly IDriveQuotaNotifier _notifier;
    private readonly TenantScope _scope;
    private readonly Guid _tenantId;
    private readonly DriveQuotaOptions _options;
    private readonly ILogger<DriveQuotaMonitor> _log;

    public DriveQuotaMonitor(
        IDriveConnectionRepository repository,
        IDriveProviderFactory factory,
        IDriveQuotaNotifier notifier,
        TenantScope scope,
        Guid tenantId,
        ILogger<DriveQuotaMonitor> log,
        DriveQuotaOptions? options = null)
    {
        _repository = repository;
        _factory = factory;
        _notifier = notifier;
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        _tenantId = tenantId;
        _log = log;
        _options = options ?? new DriveQuotaOptions();
    }

    public async Task<QuotaCheckResult> CheckAsync(DateTimeOffset nowUtc, CancellationToken ct = default)
    {
        var result = new QuotaCheckResult();

        var connection = await _repository.GetActiveAsync(_scope, _tenantId, ct).ConfigureAwait(false);
        if (connection is null)
        {
            // Bağlantı yoxdursa yoxlanacaq bir şey də yoxdur — bu, XƏTA deyil: tenant hələ
            // Drive qoşmamış ola bilər.
            _log.LogDebug("DRIVE_QUOTA_NO_ACTIVE_CONNECTION tenant={Tenant}", _tenantId);
            return result;
        }

        QuotaStatus quota;
        try
        {
            var provider = await _factory.ForConnectionAsync(connection.Id, ct).ConfigureAwait(false);
            quota = await provider.GetQuotaAsync(ct).ConfigureAwait(false);
        }
        catch (DriveConsentRevokedException ex)
        {
            // RAZILIQ LƏĞVİ ADİ NASAZLIQ DEYİL — ona görə ümumi `catch`-dən ƏVVƏL tutulur. Fərq
            // praktikdir: şəbəkə nasazlığı özü keçir, razılıq ləğvi isə HEÇ VAXT keçmir.
            // Ayrılmasaydı, bağlantı ACTIVE qalar və ekran «Aktiv» göstərməyə davam edərdi;
            // həqiqət yalnız növbəti yükləmə çökəndə üzə çıxardı.
            result.Error = ex.Message;
            result.MarkedRevoked = await _repository
                .MarkRevokedAsync(_scope, _tenantId, connection.Id, nowUtc, ct)
                .ConfigureAwait(false);

            // BİLDİRİŞ YALNIZ VƏZİYYƏT FAKTİKİ DƏYİŞDİKDƏ GEDİR: `MarkRevokedAsync`
            // idempotentdir və ikinci gün `false` qaytarır.
            if (result.MarkedRevoked)
            {
                _factory.Invalidate(connection.Id);
                await NotifyAsync(
                    "Google Drive icazəsi ləğv edilib",
                    $"'{connection.GoogleAccountEmail}' hesabının icazəsi geri alınıb — yeni cərimə şəkilləri " +
                    "Drive-a YÜKLƏNMİR və bu hesabdakı köhnə şəkillər AÇILMIR. Ayarlar → Drive Bağlantısı " +
                    "bölməsindən hesabı yenidən qoşun. Cərimə yaratmaq BLOKLANMAYIB — şəkillər lokal növbədə gözləyir.",
                    ct).ConfigureAwait(false);
                result.WarningSent = true;
            }

            _log.LogError(
                "DRIVE_CONSENT_REVOKED_DETECTED connection_id={ConnectionId} state_changed={Changed}",
                connection.Id, result.MarkedRevoked);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Şəbəkə/token nasazlığı monitoru ÖLDÜRMƏMƏLİDİR — lakin udulmur da: səbəb həm
            // `drive_connections.last_error` sütununa, həm də jurnala yazılır.
            result.Error = ex.Message;
            await _repository
                .RecordErrorAsync(_scope, _tenantId, connection.Id, $"Kvota yoxlaması: {ex.Message}", ct)
                .ConfigureAwait(false);
            _log.LogError(ex, "DRIVE_QUOTA_CHECK_FAILED connection_id={ConnectionId}", connection.Id);
            return result;
        }

        result.Checked = true;
        result.Quota = quota;

        var exceeded = quota.IsFull;
        await _repository
            .UpdateQuotaAsync(_scope, _tenantId, connection.Id, quota, nowUtc, exceeded, ct)
            .ConfigureAwait(false);
        result.MarkedExceeded = exceeded;

        if (exceeded)
        {
            await NotifyAsync(
                "Google Drive dolub",
                $"'{connection.GoogleAccountEmail}' hesabında yer qalmayıb ({quota.Percent}%). Yeni cərimə " +
                "şəkilləri lokal növbədə gözləyir və yeni hesab qoşulan kimi avtomatik yüklənəcək. " +
                "Cərimə yaratmaq BLOKLANMAYIB.",
                ct).ConfigureAwait(false);
            await _repository
                .MarkQuotaWarningSentAsync(_scope, _tenantId, connection.Id, nowUtc, ct)
                .ConfigureAwait(false);
            result.WarningSent = true;
            _log.LogError(
                "DRIVE_QUOTA_EXCEEDED connection_id={ConnectionId} used_bytes={Used} total_bytes={Total}",
                connection.Id, quota.UsedBytes, quota.TotalBytes);
            return result;
        }

        if (quota.UsageRatio >= _options.WarningThreshold && ShouldWarn(connection, nowUtc))
        {
            await NotifyAsync(
                "Google Drive dolmaq üzrədir",
                $"'{connection.GoogleAccountEmail}' hesabı {quota.Percent}% doludur. Dolmadan əvvəl yeni " +
                "Drive hesabı qoşun — Ayarlar → Drive Bağlantısı.",
                ct).ConfigureAwait(false);
            await _repository
                .MarkQuotaWarningSentAsync(_scope, _tenantId, connection.Id, nowUtc, ct)
                .ConfigureAwait(false);
            result.WarningSent = true;
            _log.LogWarning(
                "DRIVE_QUOTA_WARNING connection_id={ConnectionId} percent={Percent}",
                connection.Id, quota.Percent);
        }

        return result;
    }

    /// <summary>Xəbərdarlıq eyni hədd üçün BİR dəfə göndərilir; kvota aşağı düşüb yenidən
    /// qalxarsa yenidən göndərilir.</summary>
    private bool ShouldWarn(DriveConnection connection, DateTimeOffset nowUtc) =>
        connection.QuotaWarningSentAtUtc is not DateTimeOffset sentAt
        || nowUtc - sentAt >= _options.WarningCooldown;

    private Task NotifyAsync(string title, string body, CancellationToken ct) =>
        _notifier.NotifyAsync(_tenantId, "DRIVE_QUOTA", title, body, isCritical: true, ct);
}
