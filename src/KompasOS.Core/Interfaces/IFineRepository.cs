using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Fines;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// <see cref="Fine"/> aqreqatı üçün repository portu.
/// <para>
/// <b>İdempotentlik:</b> yaradılış vaxtı bilinən <c>IdempotencyKey</c> ilə çağırışlar
/// eyni cərimə obyekti qaytarmalıdır (SPEC bölmə 4 D7 audit tapıntısı — ikiqat kəsintiyə
/// qarşı DB tərəfindəki qismən unikal indekslə birgə çıxış edir).
/// </para>
/// <remarks>
/// <b>Batch B refactor:</b> bütün metodlar <see cref="KompasOS.Core.Domain.Auth.TenantScope"/>
/// parametrini məcburi qəbul edəcək. <c>GetByIdAsync</c> hazırda "RLS-ə tabe deyil" qeydi
/// daşıyır — Batch B-də scope daxilində fail-closed guard-a keçir (SEC-008).
/// </remarks>
/// </summary>
public interface IFineRepository
{
    /// <summary>Cəriməni id-yə görə tap (yalnız daxili istifadə üçün — RLS-ə tabe deyil).</summary>
    /// <remarks>Batch B refactor: metod TenantScope parametrini məcburi qəbul edəcək və tapılan sətrin <c>tenant_id</c>-si ilə tutuşdurulacaq (uyğunsuzluqda <c>TenantMismatchException</c>).</remarks>
    Task<Fine?> GetByIdAsync(Guid fineId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Verilmiş idempotency açarı ilə əvvəllər yazılmış cəriməni tapır. Tapılmasa <c>null</c>.
    /// GUI forma açılışında bir açar yaradılır; hər klikdə <see cref="SaveAsync"/> əvəzinə
    /// use case əvvəlcə bunu çağıraraq təkrar-yaradılışı ayıra bilər.
    /// </summary>
    /// <remarks>Batch B refactor: <c>Guid tenantId</c> → <c>TenantScope scope</c>.</remarks>
    Task<Fine?> FindByIdempotencyKeyAsync(Guid tenantId, Guid idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>Aylıq İcmalda gözləyən cərimələr (PENDING_REVIEW).</summary>
    /// <remarks>Batch B refactor: <c>Guid tenantId</c> → <c>TenantScope scope</c>.</remarks>
    Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid tenantId, Guid storeId, CancellationToken cancellationToken = default);

    /// <summary>Cəriməni yaz və ya yenilə. Use case bu çağırışdan SONRA
    /// <see cref="Fine.CollectEvents"/>-i dispatcher-ə göndərməlidir (CLAUDE.md §3).</summary>
    /// <remarks>Batch B refactor: metod TenantScope parametrini məcburi qəbul edəcək — aqreqatın <c>TenantId</c>-si ilə tutuşdurma repository-də.</remarks>
    Task SaveAsync(Fine fine, CancellationToken cancellationToken = default);
}
