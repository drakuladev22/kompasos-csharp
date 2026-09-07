using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Employees;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC v2 Faza 3.3 — <see cref="EmployeeTransferRequest"/> repository portu.</summary>
public interface IEmployeeTransferRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<EmployeeTransferRequest?> GetByIdAsync(Guid tenantId, Guid requestId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<EmployeeTransferRequest?> FindOpenForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(EmployeeTransferRequest request, CancellationToken ct = default);

    /// <summary>
    /// #29 — <c>can_approve_transfer_request</c> sahibinin təsdiq növbəsi: yalnız
    /// <see cref="TransferStatus.PendingApproval"/> sətirlər.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> portda YALNIZ tək sətir oxuyan metodlar vardı
    /// (<see cref="GetByIdAsync"/>, <see cref="FindOpenForEmployeeAsync"/>). Yəni təsdiqçi
    /// gözləyən sorğuların ID-sini haradansa BİLMƏLİ idi — praktikada heç bir yol yox idi və
    /// köçürmə sorğuları <c>PENDING_APPROVAL</c>-da əbədi qalırdı.
    /// </para>
    ///
    /// <para>
    /// Defolt implementasiya AÇIQ istisna atır — susmaqla boş siyahı qaytarmaq «sorğu yoxdur»
    /// kimi oxunardı və problemi gizlədərdi.
    /// </para>
    /// </summary>
    /// <param name="storeId">
    /// Süzgəc: verilsə MƏNBƏ və ya HƏDƏF filialı bu olan sorğular qaytarılır. Yalnız birinə
    /// baxsaydıq, köçürmənin digər tərəfindəki menecer sorğunu heç vaxt görməzdi.
    /// </param>
    Task<IReadOnlyList<EmployeeTransferRequest>> ListPendingAsync(
        Guid tenantId, Guid? storeId = null, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "Bu anbar köçürmə növbəsini dəstəkləmir — `IEmployeeTransferRepository.ListPendingAsync` " +
            "implementasiya olunmayıb.");
}
