using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.AnnualLeave;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 4 — <see cref="AnnualLeaveRequest"/> repository portu.
/// <para>
/// <b>Balans ayrıca yol</b> (<see cref="ConsumeBalanceAsync"/>): şərti UPDATE + rowcount ilə
/// yarış həll olunur — iki paralel təsdiq eyni balansı «kifayətdir» deyə bilməsin
/// (Python-dakı <c>open_shift_repository.claim</c> naxışı).
/// </para>
/// </summary>
public interface IAnnualLeaveRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<AnnualLeaveRequest?> GetByIdAsync(Guid tenantId, Guid requestId, CancellationToken ct = default);

    /// <summary>İşçinin verilmiş tarix aralığında ÜST-ÜSTƏ DÜŞƏN təsdiqlənmiş məzuniyyəti varmı.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<AnnualLeaveRequest?> FindOverlappingApprovedAsync(
        Guid tenantId, Guid employeeId, DateOnly startDate, DateOnly endDate, CancellationToken ct = default);

    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(AnnualLeaveRequest request, CancellationToken ct = default);

    /// <summary>Balansdan gün çıxarır — şərti UPDATE ilə yarış həll olunur.
    /// Balans kifayət etmirsə <c>false</c> qaytarır (sətir dəyişmir).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<bool> ConsumeBalanceAsync(Guid tenantId, Guid employeeId, int year, decimal days, CancellationToken ct = default);

    /// <summary>Balansa gün qaytarır (ləğv / erkən qayıdış).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task RestoreBalanceAsync(Guid tenantId, Guid employeeId, int year, decimal days, CancellationToken ct = default);

    /// <summary>
    /// Balans sətrini OXUYUR (kiosk «İllik məzuniyyət» kartı, HR ekranları). Yazı yolu
    /// <see cref="ConsumeBalanceAsync"/>-dədir — bu metod heç nə dəyişmir.
    /// </summary>
    /// <returns>
    /// <c>null</c> — balans sətri YOXDUR, yəni HR bu işçi/il üçün hüquq hələ yazmayıb.
    /// Bu, «0 gün» DEYİL və çağıran tərəf onları qarışdırmamalıdır: «0 gün qalıb» işçiyə
    /// məzuniyyətini yandırdığını deyər, halbuki sətir sadəcə açılmayıb.
    /// </returns>
    /// <remarks>
    /// <b>Default impl <see cref="NotSupportedException"/> atır</b> — <c>null</c> qaytarmaq
    /// portu implement etməyən adapteri «balans yoxdur» kimi göstərərdi (fail-silent).
    /// Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.
    /// </remarks>
    /// <summary>
    /// FAZA 6 — BALANS SƏTRİNİ AÇIR (il dönümü / yeni işçi provisioning-i).
    ///
    /// <para>
    /// <b>İDEMPOTENT və ÜSTÜNDƏN YAZMIR</b> (<c>ON CONFLICT DO NOTHING</c>):
    /// <list type="bullet">
    ///   <item>təkrar içra köçürməni İKİ DƏFƏ əlavə etməməlidir;</item>
    ///   <item>HR sətri əl ilə düzəldibsə, avtomatik proses onun düzəlişini SİLMƏMƏLİDİR.</item>
    /// </list>
    /// </para>
    /// </summary>
    /// <returns><c>true</c> — sətir YENİ yaradıldı; <c>false</c> — artıq vardı (toxunulmadı).</returns>
    Task<bool> ProvisionBalanceAsync(
        Guid tenantId, Guid employeeId, int year,
        decimal entitledDays, decimal carriedOverDays, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IAnnualLeaveRepository.ProvisionBalanceAsync` portunu implement etmir — " +
            "illik balans sətri açıla bilmir. Sükutla «uğurlu» qaytarılmır: proses işi bitmiş sayar, " +
            "işçi isə hər təsdiqdə «balans çatmır» görərdi.");

    /// <summary>
    /// Verilmiş il üçün balans sətri OLMAYAN aktiv işçilər.
    /// <para>
    /// Süzgəc SQL-dədir: bütün heyəti yaddaşa çəkib sonra süzmək min işçili şəbəkədə
    /// hər gün mənasız yük olardı.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<(Guid EmployeeId, DateOnly? HireDate)>> ListEmployeesMissingBalanceAsync(
        Guid tenantId, int year, int limit = 500, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IAnnualLeaveRepository.ListEmployeesMissingBalanceAsync` portunu " +
            "implement etmir — balans sətri olmayan işçilər tapıla bilmir. Boş siyahı QAYTARILMIR: " +
            "o, «hamısının sətri var» kimi oxunardı.");

    /// <summary>
    /// FAZA 6 / Y-28 — TƏSDİQ GÖZLƏYƏN sorğular (HR təsdiq ekranı).
    ///
    /// <para>
    /// <b>Niyə ayrıca metod, bütün sorğuları oxuyub süzmək deyil:</b> gözləyən sorğular
    /// ilə həll edilmişlər arasındakı nisbət vaxt keçdikcə 100:1 olur — süzgəc UI-da olsaydı
    /// ekran illik arşivi çəkib sonra 99%-ni atardı.
    /// </para>
    ///
    /// <para>
    /// <b>Default impl <see cref="NotSupportedException"/> atır</b> — boş siyahı HR-ə
    /// «təsdiq gözləyən yoxdur» deyib işçinin sorğusunu GÖRÜNMƏZ edərdi.
    /// </para>
    /// </summary>
    /// <param name="limit">Bir səhifədə maksimum sətir — sərhədsiz sorğu UI-ı dondura bilər.</param>
    Task<IReadOnlyList<AnnualLeaveRequest>> ListPendingAsync(
        Guid tenantId, int limit = 200, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IAnnualLeaveRepository.ListPendingAsync` portunu implement etmir — " +
            "təsdiq gözləyən illik məzuniyyət sorğuları oxuna bilmir. Boş siyahı QAYTARILMIR: " +
            "o, «təsdiq gözləyən yoxdur» kimi oxunardı.");

    Task<AnnualLeaveBalance?> GetBalanceAsync(
        Guid tenantId, Guid employeeId, int year, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IAnnualLeaveRepository.GetBalanceAsync` portunu implement etmir — " +
            "illik məzuniyyət balansı oxuna bilmir.");
}
