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
    /// <summary>
    /// SPEC Faza 3 defoltu: 5 uğursuz cəhd / 15 dəqiqə kilid; PIN 4 rəqəm.
    ///
    /// <para>
    /// <b>Niyə maksimum 8 DEYİL, 4:</b> əvvəl burada 4–8 yazılmışdı, LAKİN kiosk PIN pad-i
    /// sabit 4 rəqəm qəbul edirdi. Yəni HR 6 rəqəmli PIN yarada bilirdi və həmin işçi
    /// kioskda HEÇ VAXT giriş edə bilmirdi — iki qat bir-birinə zidd idi. İndi hər ikisi
    /// EYNİ mənbədən (<c>PIN_MIN_LENGTH</c>/<c>PIN_MAX_LENGTH</c>) oxuyur; defolt isə
    /// məhsulun FAKTİKİ davranışına bərabərləşdirilib ki, mövcud quraşdırmalarda heç nə
    /// dəyişməsin. Daha uzun PIN istəyən sahibkar hər iki həddi Root panelindən qaldırır
    /// (məs. 6/6) — pad da, HR da dərhal ona tabe olur.
    /// </para>
    /// </summary>
    public static readonly PinPolicy Default = new(
        MaxFailedAttempts: 5,
        LockoutMinutes: 15,
        MinPinLength: 4,
        MaxPinLength: 4);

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
    /// <summary>Ən uzun icazə verilən PIN — pad və HR ekranı bu tavana tabedir.</summary>
    public const int MaxAllowedPinLength = 12;

    public static PinPolicy From(
        int rawMaxFailedAttempts, int rawLockoutMinutes,
        int rawMinPinLength = 0, int rawMaxPinLength = 0)
    {
        var min = Clamp(rawMinPinLength, Default.MinPinLength, MaxAllowedPinLength);
        var max = Clamp(rawMaxPinLength, Default.MaxPinLength, MaxAllowedPinLength);

        // Root min > max yazsa dəyərlər YER DƏYİŞİR, istisna atılmır: səhv konfiqurasiya
        // bütün kioskları bloklamamalıdır (PIN daxil edilə bilməyən pad = işə başlaya
        // bilməyən şəbəkə). Hər iki dəyər onsuz da öz tavanına sıxılıb.
        if (min > max) (min, max) = (max, min);

        return Default with
        {
            MaxFailedAttempts = Clamp(rawMaxFailedAttempts, Default.MaxFailedAttempts, MaxAllowedFailedAttempts),
            LockoutMinutes = Clamp(rawLockoutMinutes, Default.LockoutMinutes, MaxAllowedLockoutMinutes),
            MinPinLength = min,
            MaxPinLength = max,
        };
    }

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

        // PIN UZUNLUĞU DA ROOT PARAMETRİDİR.
        //
        // <b>Nə sınmışdı:</b> `MinPinLength`/`MaxPinLength` yalnız `Default`-da sabit idi və
        // heç bir açardan oxunmurdu. Nəticə TƏKCƏ konfiqurasiya boşluğu deyildi: HR ekranı
        // 4–8 rəqəmli PIN yaratmağa İCAZƏ VERİRDİ, kiosk pad-i isə 4-cü rəqəmdən sonra
        // avtomatik göndərirdi — yəni 6 rəqəmli PIN alan işçi heç vaxt giriş edə bilmirdi.
        var minLen = await limits
            .GetIntAsync(tenantScope, SystemLimitKey.PinMinLength, cancellationToken)
            .ConfigureAwait(false);
        var maxLen = await limits
            .GetIntAsync(tenantScope, SystemLimitKey.PinMaxLength, cancellationToken)
            .ConfigureAwait(false);

        return From(attempts, minutes, minLen, maxLen);
    }
}
