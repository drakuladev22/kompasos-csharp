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
