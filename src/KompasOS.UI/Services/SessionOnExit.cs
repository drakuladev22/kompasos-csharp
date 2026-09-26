using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services;

/// <summary>
/// Proqram bağlananda açıq sessiyanı SERVERDƏ bitirir.
///
/// <para>
/// <b>Nə sınmışdı (2026-09-26, real hesabla sınaqda görüldü):</b> pəncərəni bağlamaq
/// sessiyanı bitirmirdi — sətir «Açıq sessiyalar»da hərəkətsizlik müddəti (15 dəq) dolana
/// qədər «açıq» qalırdı. Operator artıq bağlanmış kompüteri «hələ daxildir» sanırdı,
/// oğurlanmış/itmiş cihazın sessiyası isə nəzəri olaraq həmin müddətdə etibarlı idi.
/// Yalnız yan menyudakı «Çıxış» sessiyanı bitirirdi.
/// </para>
///
/// <para>
/// <b>Niyə vaxt sərhədi var:</b> ləğv şəbəkə tələb edir. Şəbəkə yoxdursa bağlanmanı
/// gözlətmək «pəncərə bağlandı, proqram hələ işləyir» görüntüsü yaradardı. Sərhəd
/// keçsə proqram YENƏ bağlanır — sətir isə öz hərəkətsizlik müddəti ilə sönür (əvvəlki
/// davranış, yəni ən pis halda heç nə itmir).
/// </para>
///
/// <para>
/// <b>Niyə <see cref="Task.Run(Func{Task})"/>:</b> çağırış UI thread-indən, bağlanma
/// anında gəlir. Asinxron işi orada bloklayıb gözləmək dispatcher-ə qayıdan davamla
/// qarşılıqlı kilid riskidir; fon thread-ində icra onu tamamilə aradan qaldırır.
/// </para>
/// </summary>
public static class SessionOnExit
{
    /// <summary>
    /// Bağlanmada ləğv üçün maksimum gözləmə. Hosted servislərin dayanma müddətindən
    /// (5 s) qısadır — ikisi ardıcıl gəlir və cəmi istifadəçinin hiss edəcəyi həddi keçməməlidir.
    /// </summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);

    /// <returns>
    /// <c>true</c> — sessiya vaxtında bitirildi; <c>false</c> — sessiya yox idi, vaxt keçdi
    /// və ya xəta oldu (hər üç halda bağlanma DAVAM EDİR).
    /// </returns>
    public static bool End(ISessionLifecycle? lifecycle, ILogger? log, TimeSpan? timeout = null)
    {
        if (lifecycle is null || !lifecycle.HasActiveSession) return false;

        var limit = timeout ?? DefaultTimeout;
        // `using` YOXDUR: vaxt keçəndə fon işi hələ token-i işlədə bilər və atılmış
        // mənbədən qeydiyyat `ObjectDisposedException` verərdi. Proses onsuz da bağlanır.
        var cts = new CancellationTokenSource(limit);
        try
        {
            var ending = Task.Run(() => lifecycle.EndAsync(SessionEndReason.AppClosed, cts.Token));

            // Token-ə hörmət etməyən implementasiya da bağlanmanı saxlaya bilməsin deyə
            // gözləmənin ÖZÜ də sərhədlidir.
            if (ending.Wait(limit))
            {
                log?.LogInformation("SESSION_ENDED_ON_EXIT");
                return true;
            }

            log?.LogWarning("SESSION_END_ON_EXIT_TIMEOUT limit={Limit} — sətir hərəkətsizlik müddəti ilə sönəcək.", limit);
            return false;
        }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "SESSION_END_ON_EXIT_FAILED — sətir hərəkətsizlik müddəti ilə sönəcək.");
            return false;
        }
    }
}
