using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Storage;

/// <summary>
/// #54 — <c>MAX_UPLOAD_SIZE_BYTES</c> həddini <c>system_limits</c>-dən oxuyur.
///
/// <para>
/// <b>Problem:</b> açar <see cref="SystemLimitKey.MaxUploadSizeBytes"/> kimi elan olunmuşdu,
/// <see cref="DefaultLimits"/>-də dəyəri vardı və şərhlərdə «Root <c>MAX_UPLOAD_SIZE_BYTES</c>-in
/// fallback-ı» yazılırdı — LAKİN heç bir kod onu OXUMURDU. Bütün yollar
/// <see cref="EvidencePayloadValidator.DefaultMaxUploadBytes"/> sabitinə düşürdü, yəni hədd
/// müştəridən asılı olmayaraq həmişə 5 MB idi. Şəbəkəsi yaxşı olan şirkət 20 MB-lıq PDF
/// hesabatını yükləyə bilmirdi, zəif kanallı isə həddi aşağı sala bilmirdi.
/// </para>
///
/// <para>
/// <b>Niyə per-tenant oxunur:</b> <c>system_limits</c>-in açarı <c>(tenant_id, limit_key)</c>-dir.
/// Root scope ilə oxumaq başqa şirkətin dəyərini tətbiq edərdi.
/// </para>
/// </summary>
public static class SystemLimitsUploadLimit
{
    /// <summary>
    /// Aşağı hüdud — 64 KB. Bundan kiçik hədd praktikada bütün sübut şəkillərini rədd edərdi,
    /// yəni səhv yazılmış bir rəqəm cərimə sübutlarını SÜKUTLA dayandırardı.
    /// </summary>
    public const int MinUploadBytes = 64 * 1024;

    /// <summary>
    /// Yuxarı hüdud — 64 MB. Drive yükləməsi tək sorğuda gedir və bayt massivi TAM olaraq
    /// yaddaşa oxunur; daha böyük hədd kassa PC-sində <c>OutOfMemoryException</c> deməkdir.
    /// </summary>
    public const int MaxUploadBytes = 64 * 1024 * 1024;

    /// <summary>
    /// Həddi oxuyur. <b>Fallback sükutlu deyil</b> — mənasız dəyər loglanır və defolt qalır.
    /// </summary>
    public static async Task<int> LoadAsync(
        ISystemLimits limits, TenantScope scope, ILogger log, CancellationToken ct = default)
    {
        if (limits is null) throw new ArgumentNullException(nameof(limits));
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        if (log is null) throw new ArgumentNullException(nameof(log));

        try
        {
            var raw = await limits.GetIntAsync(scope, SystemLimitKey.MaxUploadSizeBytes, ct)
                .ConfigureAwait(false);

            if (raw >= MinUploadBytes && raw <= MaxUploadBytes) return raw;

            log.LogWarning(
                "UPLOAD_LIMIT_OUT_OF_RANGE key={Key} value={Value} min={Min} max={Max} — defolt tətbiq olunur.",
                SystemLimitKey.MaxUploadSizeBytes, raw, MinUploadBytes, MaxUploadBytes);
            return EvidencePayloadValidator.DefaultMaxUploadBytes;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // DB əlçatmazdırsa yükləmə DAYANMAMALIDIR — 5 MB-lıq defolt qoruma qalır.
            log.LogWarning(ex, "UPLOAD_LIMIT_READ_FAILED — defolt {Bytes} bayt tətbiq olunur.",
                EvidencePayloadValidator.DefaultMaxUploadBytes);
            return EvidencePayloadValidator.DefaultMaxUploadBytes;
        }
    }
}
