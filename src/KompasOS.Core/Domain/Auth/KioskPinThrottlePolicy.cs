using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Policies;

namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// Y-35 (qalıq) — TERMİNAL-səviyyəli PIN throttle-un Root parametrləri (SEC-01/SEC-05).
///
/// <para>
/// <b>PROBLEM:</b> <c>KIOSK_STORE_PIN_MAX_FAILED_ATTEMPTS</c> və
/// <c>KIOSK_STORE_PIN_LOCKOUT_MINUTES</c> canlı bazada mövcud idi, Root panelində
/// görünürdü — lakin <c>InMemoryPinThrottle</c> üç dəyəri də HARDCODE edirdi
/// (5 cəhd / 2 dəqiqəlik pəncərə / 15 dəqiqəlik kilid). Nəticədə işçi PIN ekranı
/// konfiqurasiya olunurdu, terminal throttle-ı isə yox: Root iki fərqli davranış görürdü.
/// </para>
///
/// <para>
/// <b>BİR AÇAR İKİ İŞ GÖRÜR (SPEC-dən, uydurma deyil):</b>
/// <c>KIOSK_STORE_PIN_LOCKOUT_MINUTES</c> HƏM sayğac pəncərəsidir, HƏM kilid müddəti —
/// SPEC-in öz təsviri belədir («Terminal PIN throttle: pəncərə + kilid müddəti, dəqiqə»)
/// və DB tərəfi də eyni: <c>store_pin_throttle.window_started_at</c> sütununun izahı
/// «<c>KIOSK_STORE_PIN_LOCKOUT_MINUTES</c> qədər vaxt ötübsə sayğac YENİDƏN başlayır».
/// C#-dakı ayrıca 2 dəqiqəlik pəncərə SPEC-də QARŞILIĞI OLMAYAN uydurma idi.
/// </para>
///
/// <para>
/// <b>HƏDLƏR SPEC-DƏNDİR:</b> cəhd 5…50 (defolt 20), müddət 1…60 dəqiqə (defolt 15).
/// Defolt 20-nin 5-dən böyük olması QƏSDƏNDİR: sayğac TERMİNAL-səviyyəlidir və mağazada
/// onlarla işçi eyni terminalda PIN yazır. Aşağı hədd bir nəfərin PIN-i unutmasını bütün
/// mağaza üçün xidmətdən imtinaya çevirir (SPEC-in <c>store_pin_throttle</c> bölməsi məhz
/// bu ssenarini sənədləşdirir).
/// </para>
/// </summary>
public sealed record KioskPinThrottlePolicy(int MaxFailedAttempts, TimeSpan WindowAndLockout)
{
    /// <summary>SPEC defoltu: 20 cəhd / 15 dəqiqəlik pəncərə və kilid.</summary>
    public static readonly KioskPinThrottlePolicy Default = new(20, TimeSpan.FromMinutes(15));

    /// <summary>SPEC <c>min_value</c>: 5.</summary>
    public const int MinAllowedAttempts = 5;

    /// <summary>SPEC <c>max_value</c>: 50.</summary>
    public const int MaxAllowedAttempts = 50;

    /// <summary>SPEC <c>min_value</c>: 1 dəqiqə.</summary>
    public const int MinAllowedMinutes = 1;

    /// <summary>SPEC <c>max_value</c>: 60 dəqiqə.</summary>
    public const int MaxAllowedMinutes = 60;

    /// <summary>
    /// Xam <c>system_limits</c> dəyərlərindən siyasət. İstisna ATMIR — qüsurlu Root sətri
    /// bütün kiosk girişini bloklamamalıdır; diapazondan kənar dəyər SPEC hədlərinə sıxılır,
    /// yazılmamış (<c>&lt;= 0</c>) dəyər isə defolta düşür.
    /// </summary>
    public static KioskPinThrottlePolicy From(int rawMaxFailedAttempts, int rawLockoutMinutes)
    {
        var attempts = Clamp(rawMaxFailedAttempts, Default.MaxFailedAttempts, MinAllowedAttempts, MaxAllowedAttempts);
        var minutes = Clamp(rawLockoutMinutes, (int)Default.WindowAndLockout.TotalMinutes, MinAllowedMinutes, MaxAllowedMinutes);
        return new KioskPinThrottlePolicy(attempts, TimeSpan.FromMinutes(minutes));
    }

    private static int Clamp(int raw, int fallback, int min, int max)
    {
        if (raw <= 0) return fallback;
        if (raw < min) return min;
        return raw > max ? max : raw;
    }

    /// <summary>
    /// Root-un təyin etdiyi terminal throttle limitlərini oxuyur.
    /// <paramref name="tenantScope"/> <c>null</c> olarsa (tenant hələ məlum deyil, yaxud
    /// Root sentinel-i) <see cref="Default"/> qaytarılır — konfiqurasiya oxusu heç vaxt
    /// brute-force qapısını AÇMAMALIDIR.
    /// </summary>
    public static async ValueTask<KioskPinThrottlePolicy> LoadAsync(
        ISystemLimits? limits, TenantScope? tenantScope, CancellationToken cancellationToken = default)
    {
        if (limits is null || tenantScope is null) return Default;

        var attempts = await limits
            .GetIntAsync(tenantScope, SystemLimitKey.KioskStorePinMaxFailedAttempts, cancellationToken)
            .ConfigureAwait(false);
        var minutes = await limits
            .GetIntAsync(tenantScope, SystemLimitKey.KioskStorePinLockoutMinutes, cancellationToken)
            .ConfigureAwait(false);

        return From(attempts, minutes);
    }
}
