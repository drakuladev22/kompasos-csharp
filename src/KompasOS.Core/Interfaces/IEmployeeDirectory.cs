using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Login ekranı üçün aktiv işçilərin qısa siyahısı. RLS icazə verdiyi qədəri qaytarır;
/// verməzsə boş siyahı qayıdır — o zaman "manual daxil et" flow-una keçilir.
/// <remarks>
/// <b>Wave 7 tenant izolyasiyası:</b> köhnə <c>ListActiveAsync(ct)</c> imzası RLS söndürülmüş
/// service_role bağlantısı ilə cross-tenant sızma vektoru idi (bax
/// <c>docs/TENANT_ISOLATION_ANALYSIS.md</c> §2.2). Yeni çağırılar
/// <see cref="ListActiveAsync(TenantScope, CancellationToken)"/>-a köçürülməlidir; SQL-də
/// <c>WHERE is_active = TRUE AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)</c>
/// tətbiq edilir və Root scope halında filter atılır (vendor onboard/canary üçün).
/// </remarks>
/// </summary>
public interface IEmployeeDirectory
{
    /// <summary>Wave 7-dən əvvəlki tenant-siz oxu — cross-tenant sızma riski var.</summary>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Tenant-scope-lu oxu. Adi scope halında WHERE-ə <c>tenant_id = @tenantId</c> əlavə olunur
    /// (fail-closed — login PIN seçici öz tenant-ının işçilərini görür). Root scope halında
    /// filter atılır (bootstrap/canary üçün cross-tenant baxış — bilərəkdən seçilmiş sentineldir).
    /// <para>
    /// <b>Default impl:</b> köhnə tenant-siz metoda düşür ki, test/in-memory adapter-ləri
    /// override etməyə məcbur olmasın. Real Postgres adapter-i
    /// (<c>SupabaseEmployeeDirectory</c>) override edir və <c>tenant_id</c> filterini əlavə edir
    /// (sütun sxemada varsa — legacy tenant miqrasiyaları üçün sxema-adaptiv).
    /// </para>
    /// </summary>
    Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(TenantScope tenantScope, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return ListActiveAsync(cancellationToken);
#pragma warning restore CS0618
    }

    /// <summary>
    /// BİR FİLİALIN aktiv işçiləri. «Filiala tapşırıq» axınında filialın MƏSUL şəxsini
    /// (<see cref="SystemRole.StoreManager"/>) tapmaq üçün yeganə etibarlı oxu yoludur.
    ///
    /// <para>
    /// <b>Niyə ayrıca metod, <see cref="ListActiveAsync(TenantScope, CancellationToken)"/>-ın
    /// nəticəsini süzmək DEYİL:</b> həmin sorğu <c>ORDER BY 2 LIMIT 200</c> ilə bağlanıb
    /// (<c>SupabaseEmployeeDirectory</c>). 200-dən çox işçisi olan kirayəçidə filialın meneceri
    /// sadəcə siyahıya DÜŞMƏYƏ BİLƏR və kod «bu filialda menecer yoxdur» nəticəsinə gələr —
    /// yəni səhv, amma tamamilə inandırıcı görünən cavab. Süzgəc SQL-də olmalıdır.
    /// </para>
    ///
    /// <para>
    /// <b>Default impl QƏSDƏN <see cref="NotSupportedException"/> atır, boş siyahı QAYTARMIR:</b>
    /// boş siyahı bu axında «filiala menecer təyin edilməyib» kimi oxunur və istifadəçini
    /// mövcud olmayan problemi həll etməyə göndərir. Naxış qaynağı:
    /// <see cref="ITaskRepository.ListOpenForAssigneeAsync"/>.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<EmployeeSummary>> ListActiveByStoreAsync(
        TenantScope tenantScope, Guid storeId, CancellationToken cancellationToken = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IEmployeeDirectory.ListActiveByStoreAsync` portunu implement etmir — " +
            "filialın işçiləri oxuna bilmir. Boş siyahı QAYTARILMIR: o, «filiala menecer təyin " +
            "edilməyib» kimi oxunardı və istifadəçi olmayan nasazlığı düzəltməyə çalışardı.");

    /// <summary>
    /// DEAKTİV (anonimləşdirilməmiş) işçilər — «İstifadəçi İdarəetməsi»ndə «Bərpa» üçün.
    /// <para>
    /// <b>Niyə (canlı QA, 2026-09-26):</b> ekran yalnız aktiv işçiləri göstərirdi, «Bərpa»
    /// düyməsi isə hər sətirdə var idi — yəni deaktiv edilmiş işçini geri qaytarmağın yolu
    /// ümumiyyətlə yox idi. Anonimləşdirilmiş keçmiş işçi siyahıya düşmür: onun şəxsi
    /// məlumatı silinib, bərpa ediləcək hesab qalmayıb.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<EmployeeSummary>> ListInactiveAsync(
        TenantScope tenantScope, CancellationToken cancellationToken = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IEmployeeDirectory.ListInactiveAsync` portunu implement etmir — " +
            "deaktiv işçilər oxuna bilmir.");
}

/// <summary>
/// <paramref name="StoreId"/> ƏLAVƏ EDİLDİ (ui-p1 tələbi, EmployeesListView "Mağaza" sütunu) —
/// GERİYƏ UYUMLU sondan optional parametr, mövcud <c>SupabaseEmployeeDirectory</c> çağırışı
/// dəyişmədən compile olur (dəyər <c>null</c> qalır, sxemaya <c>store_id</c> oxuma İnfrastruktur
/// tərəfinin əlavə etməli olduğu ayrı iş). "Status" (aktiv/məzuniyyətdə/işdən çıxarılıb) sahəsi
/// QƏSDƏN ƏLAVƏ EDİLMƏYİB: bu metod <c>ListActiveAsync</c>-dir — SQL-i HƏMİŞƏ
/// <c>WHERE is_active = TRUE</c> ilə filtrlənir (login/kiosk PIN seçici üçün), ona görə
/// qaytardığı hər sətir artıq "aktiv"dir; "məzuniyyətdə/işdən çıxarılıb" DEYƏRLƏRİ bu axından
/// STRUKTUR OLARAQ görünə BİLMƏZ. Admin "Employees List" ekranı bütün statusları göstərmək
/// istəyirsə, bu, AYRI bir port/sorğu tələb edir (TƏXMİN etmək əvəzinə açıq eskalasiya edildi).
/// </summary>
public sealed record EmployeeSummary(
    Guid Id, string FullName, SystemRole Role, string? Position, Guid? StoreId = null);
