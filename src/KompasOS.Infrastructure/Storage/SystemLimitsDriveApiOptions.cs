using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Storage;

/// <summary>
/// Y-41 — <see cref="DriveApiOptions"/>-u <c>system_limits</c>-dən qurur.
///
/// <para>
/// <b>Problem:</b> <c>DRIVE_REQUEST_TIMEOUT_SECONDS</c>, <c>DRIVE_MAX_RETRIES</c> və
/// <c>DRIVE_TOKEN_REFRESH_MARGIN_SECONDS</c> canlı bazada VAR, Root panelində görünür və
/// dəyişdirilə bilirdi — lakin bütün layihədə yalnız <c>new DriveApiOptions()</c> işlədilirdi,
/// yəni dəyişiklik HEÇ NƏYƏ təsir etmirdi. Mağazanın kanalı zəifdirsə administratorun
/// taymautu artırması nəticəsiz qalırdı.
/// </para>
///
/// <para>
/// <b>Niyə per-tenant:</b> <c>system_limits</c>-in PK-si <c>(tenant_id, limit_key)</c>-dir.
/// Şirkətlərin şəbəkə şəraiti fərqlidir; Root scope ilə oxumaq başqa şirkətin dəyərini
/// tətbiq edərdi.
/// </para>
///
/// <para>
/// <b>Fallback SÜKUTLU DEYİL:</b> oxuna bilməyən və ya mənasız (≤ 0) hər dəyər üçün səbəb
/// loglanır və <see cref="DefaultLimits"/> dəyəri tətbiq olunur.
/// </para>
/// </summary>
public static class SystemLimitsDriveApiOptions
{
    /// <summary>Taymautun yuxarı həddi. Root panelə «86400» yazmaq yükləmə işçisini sonsuz
    /// asardı — növbə dayanar və heç bir sübut şəkli getməzdi.</summary>
    public const double MaxRequestTimeoutSeconds = 600;

    /// <summary>Təkrar cəhdlərin yuxarı həddi: eksponensial gecikmə (2^n) 8-də ~4 dəqiqədir.</summary>
    public const int MaxRetryCount = 8;

    public static async Task<DriveApiOptions> LoadAsync(
        ISystemLimits limits, TenantScope scope, ILogger log, CancellationToken ct = default)
    {
        if (limits is null) throw new ArgumentNullException(nameof(limits));
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        if (log is null) throw new ArgumentNullException(nameof(log));

        var fallback = new DriveApiOptions();
        try
        {
            var timeout = ClampDouble(
                (double)await limits.GetDecimalAsync(scope, SystemLimitKey.DriveRequestTimeoutSeconds, ct).ConfigureAwait(false),
                SystemLimitKey.DriveRequestTimeoutSeconds, fallback.RequestTimeoutSeconds, MaxRequestTimeoutSeconds, log);

            var retries = ClampInt(
                await limits.GetIntAsync(scope, SystemLimitKey.DriveMaxRetries, ct).ConfigureAwait(false),
                SystemLimitKey.DriveMaxRetries, fallback.MaxRetries, MaxRetryCount, log);

            var margin = ClampInt(
                await limits.GetIntAsync(scope, SystemLimitKey.DriveTokenRefreshMarginSeconds, ct).ConfigureAwait(false),
                SystemLimitKey.DriveTokenRefreshMarginSeconds, fallback.TokenRefreshMarginSeconds,
                // Marja access token-in ömründən (adətən 3600 s) kiçik olmalıdır; böyük marja
                // hər sorğuda yenidən token istəməyə gətirib çıxarardı.
                maximum: 1800, log);

            return fallback with
            {
                RequestTimeoutSeconds = timeout,
                MaxRetries = retries,
                TokenRefreshMarginSeconds = margin,
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // DB əlçatmazdırsa Drive alt-sistemi DAYANMAMALIDIR — sübut şəkilləri onsuz da
            // offline növbədədir və defolt hədlərlə göndərilə bilər.
            log.LogWarning("DRIVE_LIMITS_UNREADABLE error={ExType} — defolt hədlər işlədilir.", ex.GetType().Name);
            return fallback;
        }
    }

    private static double ClampDouble(double value, SystemLimitKey key, double fallback, double maximum, ILogger log)
    {
        if (value <= 0)
        {
            log.LogWarning("DRIVE_LIMIT_INVALID key={Key} value={Value} — fallback {Fallback} işlədilir.",
                key, value.ToString(CultureInfo.InvariantCulture), fallback);
            return fallback;
        }
        if (value > maximum)
        {
            log.LogWarning("DRIVE_LIMIT_CLAMPED key={Key} requested={Value} applied={Max}",
                key, value.ToString(CultureInfo.InvariantCulture), maximum);
            return maximum;
        }
        return value;
    }

    private static int ClampInt(int value, SystemLimitKey key, int fallback, int maximum, ILogger log)
    {
        if (value <= 0)
        {
            log.LogWarning("DRIVE_LIMIT_INVALID key={Key} value={Value} — fallback {Fallback} işlədilir.",
                key, value, fallback);
            return fallback;
        }
        if (value > maximum)
        {
            log.LogWarning("DRIVE_LIMIT_CLAMPED key={Key} requested={Value} applied={Max}", key, value, maximum);
            return maximum;
        }
        return value;
    }
}
