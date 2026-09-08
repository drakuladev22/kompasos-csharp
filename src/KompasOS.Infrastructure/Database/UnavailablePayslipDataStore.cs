using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.UseCases;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// <see cref="IPayslipDataStore"/>-un QƏSDƏN İMTİNA EDƏN implementasiyası — maaş məlumatı
/// canlı sxemdə MÖVCUD DEYİL.
///
/// <para>
/// <b>Nə sınmışdı (#61):</b> istehsalat konteynerində bu portun yerinə
/// <c>InMemoryPayslipDataStore</c> qeydiyyatdan keçmişdi və o, <b>UYDURMA rəqəmlər</b>
/// qaytarırdı: «Test İşçi», 800 baza, 120 bonus, 32 kəsinti. Yəni payslip ekranı yazılan
/// gün hər işçiyə ONUN OLMAYAN maaşını PDF kimi verəcəkdi. Bu, boş ekrandan qat-qat pisdir:
/// yalan rəqəm inandırıcı görünür və mübahisə mənbəyinə çevrilir.
/// </para>
///
/// <para>
/// <b>Araşdırmanın nəticəsi:</b> sxemdə nə <c>salaries</c>, nə <c>payroll</c>, nə
/// <c>compensation</c> cədvəli var; <c>kompasos.employees</c>-də maaş sütunu yoxdur — eyni
/// nəticə <see cref="UnavailableEmployeeCompensationStore"/>-da da sənədləşdirilib. Yəni
/// payslip üçün HƏQİQƏTƏN oxunacaq bir mənbə mövcud deyil.
/// </para>
///
/// <para>
/// <b>Niyə port silinmir:</b> <see cref="PayslipUseCase"/> və QuestPDF şablonu tam yazılıb;
/// maaş cədvəli əlavə olunan gün yalnız BU adapter əvəzlənəcək. Silsəydik, hazır zəncir də
/// itərdi.
/// </para>
///
/// <para>
/// <b>Niyə boş <see cref="PayslipData"/> qaytarılmır:</b> sıfırlarla dolu payslip «bu ay heç
/// nə qazanmadın» deməkdir — bu da yalandır və daha təhlükəlidir, çünki səhv görünmür.
/// </para>
/// </summary>
public sealed class UnavailablePayslipDataStore : IPayslipDataStore
{
    /// <summary>Səbəb istifadəçi dilindədir: mesaj birbaşa ekrana çıxa bilər.</summary>
    public const string ReasonAz =
        "Maaş məlumatı bu quraşdırmada mövcud deyil — payslip yaradıla bilməz. " +
        "Maaş cədvəli sxemə əlavə edilməli və `IPayslipDataStore` real anbara bağlanmalıdır.";

    public Task<PayslipData> GetMonthlyAsync(
        Guid employeeId, int year, int month, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(ReasonAz);
}
