using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Root Control Center-in ŞİRKƏT SEÇİCİSİ üçün oxu-portu: vendor-un idarə etdiyi
/// tenant-lərin siyahısı.
///
/// <para>
/// <b>NİYƏ AYRICA PORT:</b> <c>kompasos.system_limits</c>-in birincil açarı
/// <c>(tenant_id, limit_key)</c>-dir — hər şirkətin ÖZ Root parametrləri var. Vendor bir
/// PC-dən bir neçə şirkət idarə etdiyi üçün <c>ICurrentActorContext.CurrentScope</c>
/// (vendor Root hesabı) HANSI şirkətə yazılacağını demir. Bu port o sualın cavabını —
/// «hansı şirkətlər var?» — verir; seçim istifadəçidədir, təxmin edilmir.
/// </para>
///
/// <para>
/// <b>Mövcud <c>ITenantBrandingRepository</c>-dən fərqi:</b> o, BİR tenant-in brendini
/// oxuyur (tenant artıq məlumdur); bu isə tenant HƏLƏ MƏLUM DEYİLKƏN siyahı verir.
/// Ona görə də bu portun metodunda <c>TenantScope</c> parametri YOXDUR — çağırış özü
/// cross-tenant vendor əməliyyatıdır.
/// </para>
/// </summary>
public interface IRootControlTenantDirectory
{
    /// <summary>
    /// Bütün tenant-ləri şirkət adına görə sıralı qaytarır.
    ///
    /// <para>
    /// <b>Tuple-in sahələri property deyil, FIELD-dir</b> — birbaşa XAML binding-i
    /// SESSİZCƏ boş göstərər. İstifadəçi tərəf bunu öz view-model tipinə köçürməlidir
    /// (bax <c>RootControlViewModel.TenantOptionViewModel</c>).
    /// </para>
    /// <para>
    /// <b>Xəta müqaviləsi:</b> cədvəl boşdursa BOŞ siyahı qaytarılır. DB konfiqurasiya
    /// olunmayıbsa və ya sxem uyğun deyilsə — <see cref="InvalidOperationException"/> ilə
    /// AÇIQ Azərbaycanca səbəb atılır, sükutla boş siyahı QAYTARILMIR: «şirkət yoxdur» və
    /// «şirkətləri oxuya bilmədim» istifadəçi üçün tamamilə fərqli hallardır.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<(Guid TenantId, string CompanyName, string Status)>> ListAsync(
        CancellationToken cancellationToken = default);
}
