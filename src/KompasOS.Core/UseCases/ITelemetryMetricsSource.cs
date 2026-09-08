using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// #19 — bir pəncərə üçün AQREQASİYA EDİLMİŞ istifadə metrikaları.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>VendorTelemetryUseCase</c> tam yazılmışdı və vendor paneli
/// telemetriya qrafikini göstərməyə hazır idi — LAKİN <c>ReportAsync</c>-i çağıran heç nə
/// yox idi. Sayğacları haradan alacağı da müəyyən deyildi: use-case yalnız hazır
/// <see cref="int"/> dəyərləri qəbul edir. Nəticədə vendor paneli HƏMİŞƏ boş qalırdı və
/// «müştəri proqramı ümumiyyətlə işlədirmi?» sualının cavabı yox idi.
/// </para>
///
/// <para>
/// <b>PII qadağası bu portun İMZASINDADIR:</b> yalnız saylar qaytarılır — ad, ID, mağaza
/// yoxdur. Port genişlənsə belə, <see cref="Domain.Vendor.VendorTelemetry"/> aqreqatı onları
/// qəbul etməzdi; iki qat eyni qaydanı saxlayır.
/// </para>
/// </summary>
public interface ITelemetryMetricsSource
{
    /// <summary>
    /// Pəncərə <b>[start, end)</b> yarı-açıqdır: sərhəd günü iki ardıcıl hesabatda
    /// təkrarlansaydı, DAU cəmi süni şəkildə şişərdi.
    /// </summary>
    Task<TelemetryMetrics> CollectAsync(
        TenantScope scope, DateTimeOffset periodStart, DateTimeOffset periodEnd,
        CancellationToken ct = default);
}

/// <summary>
/// Bir pəncərənin sayğacları. <b>Yalnız <see cref="int"/></b> — bax
/// <see cref="ITelemetryMetricsSource"/> başlığındakı PII qadağası.
/// </summary>
/// <param name="AppVersion">
/// Quraşdırmanın versiyası. Sayğac deyil, lakin telemetriyanın mənası ondan asılıdır:
/// «hansı versiyada neçə çökmə» sualı vendor üçün əsas sualdır.
/// </param>
public sealed record TelemetryMetrics(
    int DailyActiveUsers,
    int TotalFinesIssued,
    int SyncConflicts,
    int CrashCount,
    string AppVersion);
