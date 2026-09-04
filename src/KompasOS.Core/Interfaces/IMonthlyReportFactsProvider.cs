using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Reports;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Aylıq hesabatın XAM FAKTLARI — <see cref="ReportingUseCase"/>-in giriş datası.
///
/// <para>
/// <b>NİYƏ AYRI PORT, <c>ReportingUseCase</c>-in İÇİNDƏ SORĞU YOX:</b> use case-in
/// bütün dəyəri onun SAF olmasındadır — export kilidi (4 şərt), üst-üstə düşən dövr
/// sayğacı və sahibkar payı bölgüsü DB olmadan test edilə bilir. Sorğu içəri
/// salınsaydı, hər hüquqi qayda testi canlı Postgres tələb edərdi.
/// </para>
///
/// <para>
/// <b>ÜÇ AYRI METOD, BİR «hamısını gətir» METODU YOX:</b> FAYL 1 (davamiyyət) və
/// FAYL 2 (premiya/cərimə) AYRI ixrac edilir — bölmə 6 onların qarışdırılmasını
/// qadağan edir. Yalnız davamiyyət faylını çıxaran istifadəçi cərimə sətirlərini
/// heç oxumamalıdır.
/// </para>
///
/// <para>
/// <b>TENANT İZOLYASİYASI:</b> hər metod <see cref="TenantScope"/> alır və sorğuya
/// <c>tenant_id</c> filtri MƏCBURİ tətbiq olunur. <see cref="TenantScope.Root"/> ilə
/// çağırış BU PORTDA QADAĞANDIR — hesabat həmişə bir tenant-in sənədidir; cross-tenant
/// sətirlərin bir Excel faylında qarışması məlumat sızmasıdır.
/// </para>
///
/// <para>
/// <b>MAĞAZA SÜZGƏCİ (<c>storeIds</c>) — üç fərqli hal, üç fərqli dəyər:</b>
/// </para>
/// <list type="bullet">
///   <item><c>null</c> → süzgəc YOXDUR: tenant-in BÜTÜN mağazaları.</item>
///   <item>bir elementli siyahı → yalnız o mağaza (köhnə <c>Guid? storeId</c>-nin qarşılığı).</item>
///   <item>çox elementli siyahı → mağaza QRUPU. Əsas istifadə yeri BREND filtridir:
///     «Enza Home» seçimi həmin brendin bütün filiallarını bir hesabata yığır.
///     Brend adı SQL-ə DÜŞMÜR — çağıran tərəf brendi mağaza id-lərinə çevirir
///     (<c>IStoreDirectory</c>), sorğu isə indeksli <c>store_id</c> üzərində qalır.</item>
/// </list>
/// <para>
/// <b>BOŞ siyahı «hamısı» DEMƏK DEYİL</b> — heç bir mağaza deməkdir və boş nəticə qaytarır.
/// Bu QƏSDƏNDİR: mağazasız brend seçilibsə istifadəçi boş hesabat görməlidir, bütün
/// şirkətin datasını YOX. «Hamısı» yalnız <c>null</c>-dır.
/// </para>
/// </summary>
public interface IMonthlyReportFactsProvider
{
    /// <summary>FAYL 1 üçün faktlar: norma/faktiki gün, off-day, icazəsiz qayıb.</summary>
    /// <param name="storeIds">Bax: interfeys səviyyəsindəki «MAĞAZA SÜZGƏCİ» bölməsi.</param>
    Task<IReadOnlyList<EmployeeAttendanceFacts>> LoadAttendanceFactsAsync(
        TenantScope tenantScope, ReportRange range, IReadOnlyCollection<Guid>? storeIds = null, CancellationToken ct = default);

    /// <summary>FAYL 2 üçün faktlar: brutto satış və qazanılan satış xalları.</summary>
    /// <remarks>Cərimələri BURAYA qatmır — cərimənin hesabata düşüb-düşməməsi
    /// domen qaydasıdır (<see cref="Fine.IsExportable"/>), SQL qaydası deyil.</remarks>
    /// <param name="storeIds">Bax: interfeys səviyyəsindəki «MAĞAZA SÜZGƏCİ» bölməsi.</param>
    Task<IReadOnlyList<EmployeeSalesFacts>> LoadSalesFactsAsync(
        TenantScope tenantScope, ReportRange range, IReadOnlyCollection<Guid>? storeIds = null, CancellationToken ct = default);

    /// <summary>
    /// Aralığa DÜŞƏN bütün cərimələr — SÜZÜLMƏMİŞ.
    /// <para>
    /// <b>NİYƏ SÜZÜLMƏMİŞ:</b> «hansı cərimə tutula bilər» qərarı
    /// <see cref="Fine.IsExportable"/>-dədir və orada 4 şərt var. SQL-də təkrar
    /// yazılsaydı iki mənbə yaranardı — biri dəyişəndə digəri sükutla köhnə qalıb
    /// ya ikiqat tutma, ya da heç vaxt tutulmama verərdi.
    /// </para>
    /// <para>
    /// Artıq ixrac olunmuş (<c>exported_period</c> dolu) və etirazı açıq sətirlər DƏ
    /// qaytarılmalıdır — use case onları saymalı və istifadəçiyə xəbərdarlıq
    /// cümləsinə çevirməlidir (<see cref="BonusPenaltySelection.OverlapNoticeAz"/>).
    /// </para>
    /// </summary>
    /// <param name="storeIds">Bax: interfeys səviyyəsindəki «MAĞAZA SÜZGƏCİ» bölməsi.</param>
    Task<IReadOnlyList<Fine>> LoadFinesForRangeAsync(
        TenantScope tenantScope, ReportRange range, IReadOnlyCollection<Guid>? storeIds = null, CancellationToken ct = default);

    /// <summary>
    /// İşçi → «Qeyd» sütununun mətni (hər iki faylın SONUNCU əsas sütunu).
    /// Mənbəyi audit-li əl düzəlişləridir; ayrıca «sərbəst qeyd» sahəsi QƏSDƏN yoxdur —
    /// audit-siz ikinci mətn kanalı «düzəldilib, amma niyə bilinmir» halını geri gətirərdi.
    /// Belə cədvəl hələ yoxdursa BOŞ lüğət qaytarılır (sütun yaranır, xanalar boş).
    /// </summary>
    Task<IReadOnlyDictionary<Guid, string>> LoadExportNotesAsync(
        TenantScope tenantScope, ReportRange range, CancellationToken ct = default);
}
