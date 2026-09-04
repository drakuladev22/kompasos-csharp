using System;
using KompasOS.Core.Domain.ValueObjects;

namespace KompasOS.Core.Domain.Policies;

/// <summary>
/// Cərimə məbləğinin SAHİBKAR payına bölünməsi — Root parametri
/// <see cref="SystemLimitKey.FineOwnerSharePercent"/> (<c>FINE_OWNER_SHARE_PERCENT</c>).
///
/// <para>
/// <b>NƏ EDİR:</b> artıq mövcud olan cərimə məbləğini İKİYƏ bölür —
/// «sahibkar hesabına köçən pay» + «qalıq». Nümunə: 100.00 AZN cərimə, 70% →
/// 70.00 sahibkar payı, 30.00 qalıq.
/// </para>
///
/// <para>
/// <b>NƏ ETMİR (VACİB):</b> işçidən tutulan məbləği DƏYİŞMİR. Cərimənin özü
/// <see cref="KompasOS.Core.Domain.Fines.Fine.Amount"/>-də qalır; bu tip yalnız
/// hesabatda göstərilən BÖLGÜdür. Ona görə burada nə validasiya qapısı, nə
/// audit yazısı var — heç bir pul hərəkəti bu tipdən asılı deyil.
/// </para>
///
/// <para>
/// <b>NİYƏ QALIQ <c>full − ownerShare</c>-dir, <c>full × (100−p)%</c> DEYİL:</b>
/// iki müstəqil yuvarlaqlaşdırma cəmi orijinaldan 0.01 AZN fərqləndirə bilər
/// (məs. 33.33 × 70% = 23.331 → 23.33 və 33.33 × 30% = 9.999 → 10.00; cəm 33.33
/// çıxır, lakin başqa məbləğlərdə 0.01 sürüşmə yaranır). Mühasib faylda
/// <c>SUM(K:K) + SUM(L:L) = SUM(G:G)</c> gözləyir — çıxma bunu ZƏMANƏTLƏ verir.
/// </para>
/// </summary>
public readonly record struct FineSharePolicy
{
    /// <summary>Faizin yuxarı həddi — 100%-dən çox pay riyazi cəfəngiyyatdır
    /// (qalıq mənfi çıxardı). Root səhv dəyər yazsa <see cref="From"/> kəsir.</summary>
    public const decimal MaxPercent = 100m;

    private FineSharePolicy(decimal ownerSharePercent) => OwnerSharePercent = ownerSharePercent;

    /// <summary>Sahibkar payı faizi, 0–100 aralığında.</summary>
    public decimal OwnerSharePercent { get; }

    /// <summary>Bölünmə təyin edilibmi (faiz &gt; 0).</summary>
    public bool IsConfigured => OwnerSharePercent > 0m;

    /// <summary>Bölünmə söndürülmüş siyasət — bütün məbləğ qalıqda qalır.</summary>
    public static FineSharePolicy Disabled => new(0m);

    /// <summary>
    /// Root dəyərindən siyasət qurur. Yararsız dəyər İSTİSNA ATMIR, KƏSİLİR:
    /// mənfi → 0, 100-dən böyük → 100. Səbəb: bu parametr hesabat yolunda
    /// oxunur və bir səhv Root sətri bütün aylıq ixracı bloklamamalıdır.
    /// </summary>
    public static FineSharePolicy From(decimal rawPercent)
    {
        if (rawPercent <= 0m) return Disabled;
        return new FineSharePolicy(rawPercent > MaxPercent ? MaxPercent : rawPercent);
    }

    /// <summary>Sahibkar hesabına köçən pay. <see cref="Money"/> konstruktoru
    /// ROUND_HALF_UP ilə 2 onluğa yuvarlaqlaşdırır.</summary>
    public Money OwnerShareOf(Money full)
    {
        if (!IsConfigured || full.IsZero) return Money.Zero;
        return new Money(full.Amount * OwnerSharePercent / 100m);
    }

    /// <summary>Qalıq — HƏMİŞƏ <c>full − ownerShare</c> (bax tip başlığı).</summary>
    public Money RemainderOf(Money full) => full - OwnerShareOf(full);

    /// <summary>Root panelində və hesabat altlığında göstərilən vəziyyət.</summary>
    public string StatusAz => IsConfigured
        ? $"Sahibkar payı: {OwnerSharePercent:0.##}% (qalıq {100m - OwnerSharePercent:0.##}%)"
        : "Söndürülüb — sahibkar payı faizi təyin edilməyib (bölünmə göstərilmir)";
}
