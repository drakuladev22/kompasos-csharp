using System;
using KompasOS.Core.Domain.ValueObjects;

namespace KompasOS.Core.Domain.Policies;

/// <summary>Gecikmə növü — hər biri MÜSTƏQİL idarə olunur.</summary>
public enum LatenessKind
{
    /// <summary>
    /// FASİLƏDƏN gecikmə — işçi icazə alıb çıxıb, ayrılmış vaxtdan gec qayıdıb
    /// (<c>leave_requests.delay_minutes</c>).
    /// </summary>
    BreakReturn = 0,

    /// <summary>
    /// İŞƏ gecikmə — işçi növbənin başlanğıcına gecikib
    /// (<c>attendance_records.late_minutes</c>, <c>LATE_TOLERANCE_MINUTES</c> güzəştindən sonra).
    /// </summary>
    WorkArrival = 1,
}

/// <summary>
/// Gecikmə dəqiqələrini AZN cəriməsinə çevirən İDARƏ OLUNAN siyasət.
///
/// <para>
/// <b>Niyə vahid siyasət:</b> əvvəl yalnız fasilə gecikməsinin dərəcəsi vardı
/// (köhnə `DelayFinePolicy` — bu tipdə birləşdirildi), işə gecikmə isə <c>late_minutes</c> kimi qeyd olunurdu,
/// amma pul tərəfi ÜMUMİYYƏTLƏ yox idi. Üstəlik Root Control ekranında
/// <c>late_fine_percentage</c> / <c>max_monthly_fine_percentage</c> / <c>auto_fine_triggers</c>
/// parametrləri göstərilirdi və HEÇ BİR KOD onları oxumurdu — Root dəyəri dəyişir, saxlanılır,
/// heç nə baş vermirdi. İndi hər iki növ eyni, real oxunan mexanizmdən keçir.
/// </para>
///
/// <para><b>Hər növ üçün iki Root parametri:</b></para>
/// <list type="table">
///   <item><term>Fasilə</term><description>
///     <c>DELAY_FINE_RATE_PER_MINUTE</c> + <c>DELAY_FINE_MAX_PER_INCIDENT</c></description></item>
///   <item><term>İşə gecikmə</term><description>
///     <c>LATE_ARRIVAL_FINE_RATE_PER_MINUTE</c> + <c>LATE_ARRIVAL_FINE_MAX_PER_INCIDENT</c></description></item>
/// </list>
///
/// <para>
/// <b>BR-002 (Python-dan qorunur):</b> dərəcə defolt <c>0.00</c>-dır və bu, «hələ qərar
/// verilməyib» deməkdir — təyin edilməmiş dərəcə ilə avtomatik pul kəsmək hüquqi riskdir.
/// 0 halında sistem tam işləyir, sadəcə ƏLAVƏ pul cəriməsi yaranmır. Fərq
/// <see cref="IsConfigured"/> ilə AÇIQ şəkildə bildirilir ki, UI «söndürülüb» ilə
/// «səhvən 0 qalıb» arasındakı fərqi göstərə bilsin — sükutla sıfır kəsmək qadağandır.
/// </para>
///
/// <para>
/// <b>Tavan (<see cref="MaxPerIncident"/>) niyə lazımdır:</b> tavansız 8 saatlıq gecikmə
/// 480 × dərəcə = nəzarətsiz məbləğ verir (məs. unudulmuş check-out). Tavan bunu
/// məhdudlaşdırır; <c>0</c> = tavan yoxdur (qəsdən limitsiz).
/// </para>
/// </summary>
public readonly record struct LatenessFinePolicy
{
    private LatenessFinePolicy(LatenessKind kind, decimal ratePerMinute, decimal maxPerIncident)
    {
        Kind = kind;
        RatePerMinute = ratePerMinute;
        MaxPerIncident = maxPerIncident;
    }

    public LatenessKind Kind { get; }

    /// <summary>Bir gecikmə dəqiqəsinin AZN dəyəri. <c>0</c> → bu növ üzrə cərimə yaranmır.</summary>
    public decimal RatePerMinute { get; }

    /// <summary>Bir hadisə üzrə maksimum cərimə (AZN). <c>0</c> → tavan yoxdur.</summary>
    public decimal MaxPerIncident { get; }

    /// <summary>
    /// Root bu növ üçün dərəcə təyin edibmi. <c>false</c> = cərimə yaranmayacaq.
    /// UI bunu AÇIQ göstərməlidir — istifadəçi «konfiqurasiya etdim, işləmir» vəziyyətinə
    /// düşməsin.
    /// </summary>
    public bool IsConfigured => RatePerMinute > 0m;

    /// <summary>İstifadəçiyə göstərilən vəziyyət mətni (Root Control / cərimə ekranı üçün).</summary>
    public string StatusAz => IsConfigured
        ? MaxPerIncident > 0m
            ? $"Aktiv — {RatePerMinute:0.00} AZN/dəq, hadisə üzrə tavan {MaxPerIncident:0.00} AZN"
            : $"Aktiv — {RatePerMinute:0.00} AZN/dəq, tavan yoxdur"
        : "Söndürülüb — dərəcə təyin edilməyib (pul cəriməsi yaranmır)";

    /// <summary>
    /// Gecikmə dəqiqələrinə görə cərimə məbləği.
    /// Gecikmə yoxdursa, dərəcə təyin edilməyibsə → <see cref="Money.Zero"/>.
    /// Tavan qoyulubsa nəticə onunla məhdudlaşdırılır.
    /// </summary>
    public Money AmountFor(int lateMinutes)
    {
        if (lateMinutes <= 0 || !IsConfigured) return Money.Zero;

        var raw = RatePerMinute * lateMinutes;
        if (MaxPerIncident > 0m && raw > MaxPerIncident) raw = MaxPerIncident;
        return new Money(raw);
    }

    /// <summary>
    /// <c>system_limits</c>-dən oxunmuş xam dəyərlərdən siyasət qurur.
    /// <para>
    /// Mənfi dəyərlər İSTİSNA ATMIR, <c>0</c>-a sıxılır — Python <c>from_limits</c> ilə eyni
    /// fail-safe istiqamət: qüsurlu Root sətri bütün davamiyyət/icazə axınını bloklamamalıdır,
    /// yalnız pul cəriməsini söndürməlidir (işçinin xeyrinə).
    /// </para>
    /// </summary>
    public static LatenessFinePolicy From(LatenessKind kind, decimal rawRate, decimal rawMax)
        => new(kind, Math.Max(0m, rawRate), Math.Max(0m, rawMax));

    /// <summary>Bu növ üçün dərəcə parametrinin açarı.</summary>
    public static SystemLimitKey RateKeyFor(LatenessKind kind) => kind switch
    {
        LatenessKind.BreakReturn => SystemLimitKey.DelayFineRatePerMinute,
        LatenessKind.WorkArrival => SystemLimitKey.LateArrivalFineRatePerMinute,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Naməlum gecikmə növü."),
    };

    /// <summary>Bu növ üçün tavan parametrinin açarı.</summary>
    public static SystemLimitKey MaxKeyFor(LatenessKind kind) => kind switch
    {
        LatenessKind.BreakReturn => SystemLimitKey.DelayFineMaxPerIncident,
        LatenessKind.WorkArrival => SystemLimitKey.LateArrivalFineMaxPerIncident,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Naməlum gecikmə növü."),
    };

    /// <summary>Növün istifadəçiyə göstərilən adı.</summary>
    public static string NameAz(LatenessKind kind) => kind switch
    {
        LatenessKind.BreakReturn => "Fasilədən gecikmə",
        LatenessKind.WorkArrival => "İşə gecikmə",
        _ => kind.ToString(),
    };
}
