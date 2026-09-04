using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Policies;

namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// SPEC Faza 3 — PIN limitləri.
///
/// <para>
/// <b>Y-35 düzəlişi:</b> bu sinfin şərhi əvvəl də «real dəyərlər <c>system_limits</c>-dən
/// oxunur» deyirdi, LAKİN <c>PIN_MAX_FAILED_ATTEMPTS</c> və <c>PIN_LOCKOUT_MINUTES</c>
/// açarları canlı bazada mövcud olsa da HEÇ BİR KOD tərəfindən oxunmurdu — Root panelində
/// kilid müddətini 60 dəqiqəyə qaldırırdı, sistem isə yenə 15 dəqiqədən sonra açırdı.
/// İndi <see cref="LoadAsync"/> həmin iki açarı oxuyur və
/// <c>SystemLimitUsage.Wired</c> onları «qoşulmuş» kimi göstərir.
/// </para>
/// </summary>
public sealed record PinPolicy(
    int MaxFailedAttempts,
    int LockoutMinutes,
    int MinPinLength,
    int MaxPinLength)
{
    /// <summary>SPEC Faza 3 defoltu: 5 uğursuz cəhd / 15 dəqiqə kilid; PIN 4-8 rəqəm.</summary>
    public static readonly PinPolicy Default = new(
        MaxFailedAttempts: 5,
        LockoutMinutes: 15,
        MinPinLength: 4,
        MaxPinLength: 8);

    /// <summary>Cəhd sayının yuxarı həddi — brute-force müdafiəsini praktikada söndürən dəyəri kəsir.</summary>
    public const int MaxAllowedFailedAttempts = 100;

    /// <summary>Kilid müddətinin yuxarı həddi (24 saat) — «əbədi kilid» səhvən yazıla bilməsin.</summary>
    public const int MaxAllowedLockoutMinutes = 1440;

    /// <summary>
    /// <c>system_limits</c>-dən oxunmuş XAM dəyərlərdən siyasət qurur.
    /// <para>
    /// <b>İstisna ATMIR</b> — <c>LatenessFinePolicy.From</c> ilə eyni fail-safe istiqamət:
    /// qüsurlu Root sətri bütün giriş axınını bloklamamalıdır. Lakin istiqamət BURADA
    /// TƏRSDİR: qüsurlu dəyər «limitsiz cəhd» mənasına gəlməməlidir, ona görə
    /// <c>&lt;= 0</c> → SPEC defoltu (5 / 15), həddən böyük → tavan.
    /// </para>
    /// </summary>
    public static PinPolicy From(int rawMaxFailedAttempts, int rawLockoutMinutes) => Default with
    {
        MaxFailedAttempts = Clamp(rawMaxFailedAttempts, Default.MaxFailedAttempts, MaxAllowedFailedAttempts),
        LockoutMinutes = Clamp(rawLockoutMinutes, Default.LockoutMinutes, MaxAllowedLockoutMinutes),
    };

    private static int Clamp(int raw, int fallback, int ceiling)
    {
        if (raw <= 0) return fallback;
        return raw > ceiling ? ceiling : raw;
    }

    /// <summary>
    /// Root-un təyin etdiyi PIN limitlərini oxuyur. <paramref name="tenantScope"/> məcburidir —
    /// limitlər per-tenant-dır (bax <see cref="ISystemLimits"/> Wave 7 qeydi).
    /// </summary>
    public static async ValueTask<PinPolicy> LoadAsync(
        ISystemLimits limits, TenantScope tenantScope, CancellationToken cancellationToken = default)
    {
        if (limits is null) throw new ArgumentNullException(nameof(limits));
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));

        var attempts = await limits
            .GetIntAsync(tenantScope, SystemLimitKey.PinMaxFailedAttempts, cancellationToken)
            .ConfigureAwait(false);
        var minutes = await limits
            .GetIntAsync(tenantScope, SystemLimitKey.PinLockoutMinutes, cancellationToken)
            .ConfigureAwait(false);

        return From(attempts, minutes);
    }
}
