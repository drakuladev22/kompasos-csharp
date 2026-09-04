using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Leaves;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// <see cref="LeaveRequest"/> aqreqatı üçün repository portu (SPEC bölmə 4).
/// <para>
/// <b>Sətir-kilidli oxu (<see cref="GetOpenForEmployeeForUpdateAsync"/>):</b> SEC-003 yarış halına
/// qarşı. Repo dəstəkləmirsə <see cref="GetOpenForEmployeeAsync"/>-a düşə bilər — oxu-yazı
/// pəncərəsi bağlanmır (davranış Python porta uyğundur).
/// </para>
/// </summary>
public interface ILeaveRequestRepository
{
    /// <summary>Bir işçinin AÇIQ (Outside/PendingReturnVerification/TimeoutEscalated) icazəsi.
    /// Tapılmasa <c>null</c>. STEP 1-in təkrarlanmasını bloklamaq üçün istifadə olunur.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<LeaveRequest?> GetOpenForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);

    /// <summary>Sətir-kilidli variant — STEP 2/3 axını üçün.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<LeaveRequest?> GetOpenForEmployeeForUpdateAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);

    /// <summary>Icazəni ID-yə görə tap (STEP 3 üçün).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<LeaveRequest?> GetByIdAsync(Guid tenantId, Guid leaveRequestId, CancellationToken ct = default);

    /// <summary>Kamera operatoruna görünən 🟡 sətirlər (mağaza siyahısına görə).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<LeaveRequest>> ListPendingVerificationAsync(
        Guid tenantId, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default);

    /// <summary>
    /// Kamera operatorunun TƏSDİQ NÖVBƏSİ — 🟡 <see cref="LeaveStatus.PendingReturnVerification"/>
    /// VƏ ⚠️ <see cref="LeaveStatus.TimeoutEscalated"/> sətirlər birlikdə.
    /// <para>
    /// <b>Niyə <see cref="ListPendingVerificationAsync"/>-dan ayrıdır:</b> həmin metod YALNIZ 🟡
    /// qaytarır və onun semantikasını genişləndirmək mövcud çağıranların davranışını səssizcə
    /// dəyişərdi. Təsdiq ekranı üçün isə ⚠️ sətirlər MÜTLƏQ görünməlidir: domen 45 dəqiqəlik
    /// eskalasiyadan sonra da təsdiqə icazə verir (<c>LeaveVerificationUseCase</c>-də
    /// <c>allowTimeoutEscalated</c> qolu), yəni onları siyahıdan kənarda qoymaq işçini
    /// təsdiqlənməyən icazə ilə əbədi asılı qoyardı.
    /// </para>
    /// <para>
    /// <b>Defolt implementasiya BOŞ SİYAHI QAYTARMIR</b> — <see cref="NotSupportedException"/>
    /// atır. Boş siyahı fail-silent olardı: operator növbəni «boş» görüb işçini gözlədərdi və
    /// heç bir yerdə səhv görünməzdi. Naxış <c>IFineRepository.ListVisibleForEmployeeAsync</c>
    /// ilə eynidir.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<LeaveRequest>> ListAwaitingVerificationAsync(
        Guid tenantId, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"«{GetType().Name}» adapteri təsdiq növbəsini (🟡 + ⚠️) oxumağı dəstəkləmir. " +
            "Qayıdış təsdiqi ekranı boş siyahı GÖSTƏRMƏMƏLİDİR — bu, operatorun növbəni " +
            "səhvən boş sanmasına və işçinin təsdiqsiz qalmasına aparardı.");

    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(LeaveRequest request, CancellationToken ct = default);
}
