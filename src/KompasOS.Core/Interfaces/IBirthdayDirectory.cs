using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Yaxınlaşan ad günləri — YALNIZ OXU portu (<c>kompasos.employees.date_of_birth</c>).
///
/// <para>
/// <b>Yeni cədvəl YOXDUR:</b> ad günü işçi sətrində onsuz da var; ayrıca «special_days»
/// cədvəli həmin faktı ikiləşdirər və biri köhnələrdi.
/// </para>
/// <para>
/// <b>Doğum İLİ qaytarılmır</b> (<see cref="EmployeeBirthday"/> yalnız ay/gün daşıyır):
/// bu port işçi ana ekranını qidalandırır və orada yaş GÖSTƏRİLMİR. İl sahəsi qaytarılsaydı,
/// onu ekrana çıxarmaq bir sətirlik səhv olardı — <c>EmployeeProfileUseCase</c>-in doğum
/// tarixi üçün icazə süzgəci isə məhz bunun qarşısını alır.
/// </para>
/// <para>
/// <b>Süzgəclər PORTUN ÖZÜNDƏDİR</b> (çağıran tərəfdə təkrarlanmır): yalnız
/// <c>is_active = true</c> VƏ <c>data_anonymized_at IS NULL</c> işçilər. Anonimləşdirilmiş
/// (GDPR-tipli silinmiş) işçinin ad günü göstərilsəydi, silinmə tələbi pozulardı.
/// </para>
/// </summary>
public interface IBirthdayDirectory
{
    /// <summary>
    /// Ay-gün pəncərəsinə düşən işçilər. <b>Gün fərqi hesablanmır və sıralanmır</b> —
    /// onu <see cref="BirthdayCalendar"/> edir (il sərhədi qaydası tək yerdə qalsın).
    /// </summary>
    /// <param name="window">
    /// <see cref="BirthdayCalendar.WindowFor"/> ilə qurulmuş kobud süzgəc.
    /// </param>
    Task<IReadOnlyList<EmployeeBirthday>> ListInWindowAsync(
        TenantScope tenantScope, BirthdayWindow window, CancellationToken ct = default);
}

/// <summary>Bir işçinin ad günü — <b>il YOXDUR</b>, yalnız ay/gün.</summary>
/// <param name="StoreId">İşçinin filialı — ad günü bildirişi həmin filialın həmkarlarına gedir.
/// Opsional (sonradan əlavə olunub); boşdursa bildiriş yalnız işçinin özünə gedir.</param>
public sealed record EmployeeBirthday(Guid EmployeeId, string FullName, int Month, int Day, Guid? StoreId = null);
