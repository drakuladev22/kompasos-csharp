using System;

namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// Cari əməliyyatın tenant kontekstini daşıyan immutable value object.
/// <para>
/// <b>Niyə ayrıca tip (Guid deyil):</b> <c>Guid</c> parametri "hər hansı tenant" yerinə
/// "təsdiqlənmiş kontekst" mənasını daşımır — kod-oxucusu <c>Guid.Empty</c> keçirdiyini
/// fərq etməyə bilər (bax Batch A audit: 27 UI ViewModel məhz belə çatışmazlıqla göndərirdi).
/// <see cref="TenantScope"/> tipi bir dəfə yaradılanda daxildə boş qiymət qəbul etməyi
/// STRUCTURALLY qadağan edir (ctor throw) və Roslyn signature-i "burada tenant kontekstinə
/// hörmət olunur" məsuliyyətini görünən edir.
/// </para>
/// <para>
/// <b>Root sentinel niyə <c>Guid.Empty</c> deyil:</b> <c>Guid.Empty</c> həm "hələ təyin
/// olunmayıb" (tap-me-later marker), həm də "cross-tenant əməliyyat" mənası daşıya bilərdi
/// — semantic collision. Root üçün bilərəkdən seçilmiş sentinel (<c>FFFFFFFF-…</c>)
/// audit log-da göründükdə "Master-tier aktoru cross-tenant əməliyyat etdi" oxunur;
/// <c>Guid.Empty</c> isə "kimsə context set etməyi unutdu" oxunur.
/// </para>
/// </summary>
public sealed record TenantScope
{
    private static readonly Guid RootSentinel = new("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF");

    /// <summary>Bu scope-un tenant identifikatoru. Root scope üçün <see cref="RootSentinel"/> qaytarır.</summary>
    public Guid TenantId { get; }

    /// <summary>Root (Master-tier) scope-u: cross-tenant əməliyyatlara icazə verilir.</summary>
    public bool IsRoot { get; }

    private TenantScope(Guid tenantId, bool isRoot)
    {
        TenantId = tenantId;
        IsRoot = isRoot;
    }

    /// <summary>
    /// Adi tenant scope-u yaradır. <see cref="Guid.Empty"/> HARD qadağadır — cross-cutting
    /// tap-me-later marker-ini istehsalata çıxarmağın qarşısını alır (SEC-008 icrası).
    /// </summary>
    public static TenantScope Create(Guid tenantId)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException(
                "TenantScope Guid.Empty ilə yaradıla bilməz (SEC-008: tenant kontekstsiz əməliyyat qadağandır).",
                nameof(tenantId));

        if (tenantId == RootSentinel)
            throw new ArgumentException(
                "Root sentinel-i adi tenant kimi qəbul edilmir; TenantScope.Root istifadə et.",
                nameof(tenantId));

        return new TenantScope(tenantId, isRoot: false);
    }

    /// <summary>
    /// Master (vendor) aktoru üçün xüsusi scope. Adi <see cref="Create(Guid)"/> yolu ilə
    /// yaradıla BİLMƏZ (RootSentinel açıq şəkildə qadağandır) — yalnız bu property qapıdır.
    /// </summary>
    public static TenantScope Root { get; } = new TenantScope(RootSentinel, isRoot: true);

    /// <summary>
    /// Xam <c>Guid</c>-dən DÜZGÜN scope qurur: Root sentinel-i <see cref="Root"/>-a düşür,
    /// digər dəyər <see cref="Create(Guid)"/>-ə. <see cref="Guid.Empty"/> HƏLƏ DƏ atır.
    ///
    /// <para>
    /// <b>Niyə lazım oldu.</b> <see cref="TenantId"/> Root scope üçün sentinel qaytarır,
    /// lakin sentinel <c>private</c>-dir — yəni çağıran tərəf «bu Guid Root-durmu?» sualını
    /// tipin özündən SORUŞA bilmirdi. Nəticədə 25-dən çox yerdə əl ilə yazılmış
    /// <c>x == Guid.Empty ? Root : Create(x)</c> naxışı yaranmışdı. O naxış İKİ cəhətdən səhvdir:
    /// </para>
    /// <list type="number">
    ///   <item><description>
    ///     Root sentinel-i tanımır — <see cref="Create(Guid)"/>-ə düşür və
    ///     «Root sentinel-i adi tenant kimi qəbul edilmir» istisnası ilə DAYANIR.
    ///   </description></item>
    ///   <item><description>
    ///     <see cref="Guid.Empty"/>-ni Root sayır — yəni məhz bu tipin qarşısını almaq üçün
    ///     yaradıldığı semantik toqquşmanı geri gətirir: «kontekst təyin olunmayıb» sükutla
    ///     «cross-tenant əməliyyat»a çevrilir (bax sinif başlığındakı izah, SEC-008).
    ///   </description></item>
    /// </list>
    /// <para>
    /// Bu metod hər iki halı bir yerdə düzəldir: sentinel → Root, boş → istisna.
    /// </para>
    /// </summary>
    public static TenantScope FromTenantId(Guid tenantId)
        => tenantId == RootSentinel ? Root : Create(tenantId);

    /// <summary>
    /// <see cref="Create(Guid)"/>-in istisna ATMAYAN variantı: yararsız ID üçün <c>null</c>.
    ///
    /// <para>
    /// <b>Nə üçün lazımdır:</b> bəzi portlar tarixən xam <c>Guid tenantId</c> daşıyır
    /// (məs. <c>IPinThrottle</c>) və oradan per-tenant konfiqurasiya oxumaq üçün scope
    /// qurmaq lazımdır. Belə yerlərdə <c>Guid.Empty</c> və ya Root sentinel-i gəlməsi
    /// PROQRAM AXINI DAYANDIRMAMALIDIR — o, konfiqurasiya oxusudur, təhlükəsizlik qərarı
    /// deyil; çağıran <c>null</c> görüb defolt siyasətə düşür.
    /// </para>
    /// <para>
    /// <b>Diqqət:</b> bu metod <see cref="Create(Guid)"/>-i ƏVƏZ ETMİR. Təhlükəsizlik
    /// qərarı verən yollar (grant/revoke, PIN yoxlaması, repo sorğusu) HƏLƏ DƏ
    /// <see cref="Create(Guid)"/> istifadə etməli və yararsız ID-də ÇÖKMƏLİDİR.
    /// </para>
    /// </summary>
    public static TenantScope? TryCreate(Guid tenantId)
        => tenantId == Guid.Empty || tenantId == RootSentinel
            ? null
            : new TenantScope(tenantId, isRoot: false);

    /// <summary>
    /// Scope-u gözlənilən tenant ID ilə tutuşdurur. Uyğunsuzluqda
    /// <see cref="TenantMismatchException"/> atılır (fail-closed).
    /// <para>
    /// <b>Root davranışı:</b> Master aktoru bilərəkdən cross-tenant əməliyyat edir (məs.
    /// vendor analytics, canary rollout). Assert Root üçün həmişə uğur qaytarır — bu qərar
    /// audit log-da <c>actor.role == Master</c> ilə birgə görüldüyündə anlamlı olur.
    /// </para>
    /// </summary>
    public void Assert(Guid expectedTenantId, string operation)
    {
        if (operation is null)
            throw new ArgumentNullException(nameof(operation));

        if (IsRoot)
            return;

        if (TenantId != expectedTenantId)
            throw new TenantMismatchException(expectedTenantId, TenantId, operation);
    }

    /// <summary>
    /// Yalnız test və dev bootstrap üçün factory. Real login axını
    /// <see cref="Create(Guid)"/> ilə tenant-i doldurmalıdır.
    /// <para>
    /// <b>Niyə <see cref="ObsoleteAttribute"/>:</b> production kodda istifadə edildikdə
    /// build warning verir — code-review-də "bu yol dev fallback-idir, real login yox" siqnalı.
    /// Test faylları <c>#pragma warning disable CS0618</c> ilə xəbərdarlığı susdurur.
    /// </para>
    /// </summary>
    [Obsolete("yalnız test — real login TenantScope.Create ilə doldurulmalıdır")]
    public static TenantScope ForTests(Guid tenantId) => Create(tenantId);
}
