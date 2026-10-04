using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// Cari aktorun mağaza-səviyyəli görünmə pəncərəsini daşıyan immutable value object
/// (Batch D — Wave 8). <see cref="TenantScope"/> RLS-nin BİRİNCİ qatıdır (cross-tenant leakage
/// qarşısı); <see cref="StoreScope"/> tenant-in İÇİNDƏ ROL-a görə mağaza kəsimi qoyur.
/// <para>
/// <b>Niyə ayrıca tip (Guid və ya Guid? deyil):</b> Store Manager-in "yalnız öz mağazası"
/// invariantı ilə HR_Admin-in "bütün mağazalar" invariantı eyni <c>Guid?</c> ilə ifadə
/// edilsəydi (məs. <c>null</c> = hamısı), kod-oxucusu <c>null</c>-ı "hələ təyin olunmayıb"
/// (tap-me-later marker) kimi qavraya bilərdi — eynən <c>Guid.Empty</c>-nin Batch A-dakı
/// çatışmazlığı. Ayrı tip <see cref="AllStores"/> qərarını STRUCTURAL edir və factory
/// adlarını audit log-da oxunan sətrə çevirir (<c>scope.Category</c>).
/// </para>
/// <para>
/// <b>3 kateqoriya:</b>
/// <list type="bullet">
///   <item><c>AllStores</c> — HR_Admin, CEO, Root. Tenant içində bütün mağazalar keçər
///     (Root üçün <see cref="TenantScope.Root"/> ilə birgə cross-tenant da).</item>
///   <item><c>ForStores</c> — Store Manager (hazırda 1, gələcəkdə çoxlu mağaza cluster-i).</item>
///   <item><c>SingleStore</c> — Camera Operator, Satıcı. Fiziki kioskun bağlı olduğu tək mağaza.</item>
/// </list>
/// <c>ForStores</c> və <c>SingleStore</c> texniki cəhətdən eyni ola bilər (1 mağaza) — amma
/// audit ayrıca oxunmalıdır: Camera Operator STRUCTURAL olaraq təyin olunmuşdur, Store Manager
/// isə bir neçə mağazaya yayılma POTENSİALI daşıyır (gələcəkdə). Bu ayrım cari kioskun
/// mövcud icazələrini genişləndirdiyi halda "role escalation via scope broadening" audit-inə
/// imkan verir.
/// </para>
/// </summary>
public sealed class StoreScope
{
    /// <summary>Bu scope-un ünsiyyət qurduğu tenant. Cross-tenant Root üçün <see cref="TenantScope.Root"/>.</summary>
    public TenantScope Tenant { get; }

    /// <summary>Scope-un daşıdığı mağaza ID-ləri. <c>AllStores</c> üçün boş set (hər ID keçər).</summary>
    public IReadOnlySet<Guid> StoreIds { get; }

    /// <summary>Kateqoriya adı (audit log oxunuşu üçün).</summary>
    public StoreScopeCategory Category { get; }

    private StoreScope(TenantScope tenant, IReadOnlySet<Guid> storeIds, StoreScopeCategory category)
    {
        Tenant = tenant;
        StoreIds = storeIds;
        Category = category;
    }

    /// <summary>
    /// HR_Admin/CEO/Root üçün: tenant içində bütün mağazalar keçər. Bu factory-nin özü
    /// tenant-dan asılıdır — Root cross-tenant əməliyyat üçün <see cref="TenantScope.Root"/>
    /// ötürməlidir; adi HR_Admin öz tenant scope-unu ötürməlidir (StoreScope tenant-i
    /// dublikasiya etmir, sadəcə birləşdirir).
    /// </summary>
    public static StoreScope AllStores(TenantScope tenant)
    {
        if (tenant is null)
            throw new ArgumentNullException(nameof(tenant));
        return new StoreScope(tenant, EmptySet, StoreScopeCategory.AllStores);
    }

    /// <summary>
    /// Store Manager üçün: müəyyən mağaza(lar) siyahısı. Cari iterasiyada 1 mağaza; gələcəkdə
    /// multi-store cluster üçün eyni factory işləyəcək. Boş set QADAĞADIR — semantic collision
    /// yaradardı (boş = heç bir mağaza VS boş = <c>AllStores</c>).
    /// </summary>
    public static StoreScope ForStores(TenantScope tenant, IEnumerable<Guid> storeIds)
    {
        if (tenant is null)
            throw new ArgumentNullException(nameof(tenant));
        if (storeIds is null)
            throw new ArgumentNullException(nameof(storeIds));

        var set = new HashSet<Guid>();
        foreach (var id in storeIds)
        {
            // Guid.Empty tap-me-later marker-idir; StoreScope-a düşməməlidir (SEC-008 store analoqu).
            if (id == Guid.Empty)
                throw new ArgumentException(
                    "StoreScope Guid.Empty store ID qəbul etmir (tap-me-later marker qadağandır).",
                    nameof(storeIds));
            set.Add(id);
        }

        if (set.Count == 0)
            throw new ArgumentException(
                "StoreScope.ForStores ən azı 1 mağaza tələb edir; hamısı üçün AllStores factory-si istifadə et.",
                nameof(storeIds));

        return new StoreScope(tenant, set, StoreScopeCategory.ForStores);
    }

    /// <summary>
    /// Camera Operator/Satıcı üçün: fiziki kioskun bağlı olduğu tək mağaza. Semantic olaraq
    /// <see cref="ForStores"/>-un tək-elementli halıdır, amma ayrıca kateqoriya audit log-da
    /// "kiosk-bound" oxunuşuna imkan verir (bax XML-doc yuxarıda).
    /// </summary>
    public static StoreScope SingleStore(TenantScope tenant, Guid storeId)
    {
        if (tenant is null)
            throw new ArgumentNullException(nameof(tenant));
        if (storeId == Guid.Empty)
            throw new ArgumentException(
                "StoreScope.SingleStore Guid.Empty qəbul etmir.",
                nameof(storeId));

        return new StoreScope(tenant, new HashSet<Guid> { storeId }, StoreScopeCategory.SingleStore);
    }

    /// <summary>Filiala bağlı rollar — onların əhatəsi işçinin öz filialından qurulur.</summary>
    public static bool IsStoreBound(SystemRole role) =>
        role is SystemRole.Seller or SystemRole.CameraOperator or SystemRole.StoreManager;

    /// <summary>
    /// Rolun filial əhatəsi — login VƏ rol üzrə ekran çəkilişi eyni qaydanı işlədir.
    ///
    /// <para>
    /// <b>Niyə burada, login ekranında deyil:</b> qayda əvvəl yalnız <c>LoginViewModel</c>-də idi,
    /// diaqnostika aləti isə hər rola <see cref="AllStores"/> verirdi. İki yer ayrı yazılanda
    /// biri gec-tez geri qalır; burada isə hər ikisi bu metodu çağırır.
    /// </para>
    /// <para>
    /// <b><c>null</c> = əhatə YOXDUR (fail-closed):</b> filiala bağlı rolun öz filialı yoxdursa
    /// çağıran girişi rədd etməlidir. <see cref="AllStores"/>-a düşsəydi, <c>store_id</c>-si NULL
    /// qalmış satıcı bütün şəbəkəni görərdi.
    /// </para>
    /// <para>
    /// Kamera nəzarətçisinin təyinatı boşdursa öz filialına düşür — təyinat ekranı hələ
    /// doldurulmayıbsa da operator heç olmasa öz filialını təsdiqləyə bilməlidir.
    /// </para>
    /// </summary>
    public static StoreScope? ForRole(
        TenantScope tenant, SystemRole role, Guid? homeStoreId, IReadOnlyCollection<Guid>? assignedStoreIds)
    {
        if (tenant is null)
            throw new ArgumentNullException(nameof(tenant));
        if (!IsStoreBound(role))
            return AllStores(tenant);
        if (homeStoreId is not Guid home || home == Guid.Empty)
            return null;

        return role switch
        {
            SystemRole.CameraOperator when assignedStoreIds is { Count: > 0 } =>
                ForStores(tenant, assignedStoreIds),
            SystemRole.StoreManager => ForStores(tenant, new[] { home }),
            _ => SingleStore(tenant, home),
        };
    }

    /// <summary>
    /// Scope-un verilmiş <paramref name="storeId"/>-ni əhatə etdiyini yumşaq yoxlayır (throw etmir).
    /// UI filter naxışları üçün (məs. "bu tab-ı gizlət") — assertion yerinə istifadə OLUNMUR:
    /// biznes qərar yolu <see cref="Assert(Guid, string)"/>-i çağırmalıdır, çünki throw fail-closed
    /// davranışı təmin edir.
    /// </summary>
    public bool CoversStore(Guid storeId)
    {
        if (storeId == Guid.Empty)
            return false;
        if (Category == StoreScopeCategory.AllStores)
            return true;
        return StoreIds.Contains(storeId);
    }

    /// <summary>
    /// Verilmiş <paramref name="storeId"/>-nin cari scope-a aid olduğunu təsdiq edir.
    /// Uyğunsuzluqda <see cref="StoreScopeViolationException"/> atılır (fail-closed).
    /// <c>AllStores</c> hər ID üçün uğur qaytarır.
    /// </summary>
    public void Assert(Guid storeId, string operation)
    {
        if (operation is null)
            throw new ArgumentNullException(nameof(operation));
        if (storeId == Guid.Empty)
            throw new ArgumentException(
                "Assert Guid.Empty store ID ilə çağırıla bilməz — record-un store_id sahəsi doldurulmalıdır.",
                nameof(storeId));

        if (Category == StoreScopeCategory.AllStores)
            return;

        if (!StoreIds.Contains(storeId))
            throw new StoreScopeViolationException(this, storeId, operation);
    }

    /// <summary>
    /// Şəbəkə-miqyaslı (Root/HR/CEO) əməliyyatlar üçün: scope MÜTLƏQ <see cref="StoreScopeCategory.AllStores"/>
    /// olmalıdır. Store Manager (ForStores) və ya Camera Operator (SingleStore) əməliyyatı yerinə yetirə bilməz.
    /// <para>
    /// <b>Batch D — Wave 13 D8-D9 shared helper:</b> əvvəllər <c>MultiStoreBenchmarkUseCase</c>-in private
    /// <c>RequireAllStores</c> helper-i bu funksiyanı təkrarlayırdı. Root-only siyasət (WhatsNew nəşri,
    /// BreakGlass, CanaryRollout, FraudDetection, ExecutiveDigest) hamısı eyni struktur-critical qapıdan
    /// keçir — bir yerdə saxlanılması dəyişikliyin bütün UC-lərə eyni davransasını təmin edir.
    /// </para>
    /// </summary>
    public void AssertAllStores(string operation)
    {
        if (operation is null)
            throw new ArgumentNullException(nameof(operation));
        if (Category == StoreScopeCategory.AllStores)
            return;
        // Konkret store ID kandidatı — audit mesajı üçün: Category=ForStores/SingleStore + son 4 hex.
        // Boş StoreIds AllStores-a düşürdü, bu yola gəlmir; guard olaraq Guid.Empty istifadə etmirik ki,
        // exception-in özü consistent olsun.
        var attempted = StoreIds.Count > 0 ? StoreIds.First() : Guid.NewGuid();
        throw new StoreScopeViolationException(this, attempted, operation);
    }

    /// <summary>
    /// Batch yoxlama üçün: bir neçə store ID-nin hər birinin scope-a aid olduğunu təsdiq edir.
    /// Bir dənəsi belə uyğunsuz olsa DƏRHAL throw edilir (fail-fast; qismən idxalın qarşısı).
    /// Tenant scope-u əvvəlcə ayrıca yoxlanılır — birləşmiş guard.
    /// </summary>
    public void Assert(TenantScope expectedTenant, IEnumerable<Guid> storeIds, string operation)
    {
        if (expectedTenant is null)
            throw new ArgumentNullException(nameof(expectedTenant));
        if (storeIds is null)
            throw new ArgumentNullException(nameof(storeIds));
        if (operation is null)
            throw new ArgumentNullException(nameof(operation));

        // Batch-in tenant-i cari scope-un tenant-i ilə uyğun olmalıdır — cross-tenant sızma qapısı.
        // TenantScope.Assert özü Root üçün keçir.
        Tenant.Assert(expectedTenant.TenantId, operation);

        foreach (var id in storeIds)
            Assert(id, operation);
    }

    /// <summary>
    /// Yalnız test/dev bootstrap üçün factory. Real login <see cref="AllStores"/>/<see cref="ForStores"/>/<see cref="SingleStore"/>
    /// yolu ilə doldurulmalıdır. Obsolete atributu Batch A-dakı <see cref="TenantScope.ForTests"/>
    /// naxışını izləyir — production kod-review-də warning görünsün deyə.
    /// </summary>
    [Obsolete("yalnız test — real login StoreScope.AllStores/ForStores/SingleStore ilə doldurulmalıdır")]
    public static StoreScope ForTests(TenantScope tenant, params Guid[] storeIds)
    {
        if (storeIds is null || storeIds.Length == 0)
            return AllStores(tenant);
        return storeIds.Length == 1
            ? SingleStore(tenant, storeIds[0])
            : ForStores(tenant, storeIds);
    }

    private static readonly IReadOnlySet<Guid> EmptySet = new HashSet<Guid>();
}

/// <summary>
/// <see cref="StoreScope"/>-un mənəvi kateqoriyası. Audit log oxunuşu üçün — sərt-yazımlı enum,
/// çünki string-lər audit query-lərində typo-ya açıq olur.
/// </summary>
public enum StoreScopeCategory
{
    /// <summary>HR_Admin, CEO, Root — bütün mağazalar keçər.</summary>
    AllStores = 0,

    /// <summary>Store Manager — 1 və ya çox mağaza cluster-i.</summary>
    ForStores = 1,

    /// <summary>
    /// Satıcı — kioskun bağlı olduğu tək mağaza.
    ///
    /// <para>
    /// <b>Kamera Nəzarətçisi BURAYA AİD DEYİL</b> (şərh düzəldildi 2026-09-22). Əvvəl bu
    /// sətir nəzarətçini də «tək mağaza» kimi təsvir edirdi, halbuki SPEC §4 onu
    /// ÇOX-MAĞAZALI təyin edir: <c>camera_operator_store_assignment</c> çox-çoxa cədvəldir
    /// və <see cref="Employee.CanSeeStore"/> nəzarətçi üçün məhz təyinat dəstinə baxır,
    /// <c>StoreId</c>-yə YOX. Səhv şərh oxuyanı «nəzarətçi bir filial görür» nəticəsinə
    /// gətirirdi.
    /// </para>
    /// </summary>
    SingleStore = 2
}
