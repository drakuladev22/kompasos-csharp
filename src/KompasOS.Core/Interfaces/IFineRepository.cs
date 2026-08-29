using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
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
    /// <remarks>
    /// <b>Wave 7:</b> köhnə imza — cross-tenant sızma riski var (bax
    /// <c>docs/TENANT_ISOLATION_ANALYSIS.md</c> §2.2). Yeni çağırılar
    /// <see cref="GetByIdAsync(TenantScope, Guid, CancellationToken)"/>-a köçürülməlidir.
    /// </remarks>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<Fine?> GetByIdAsync(Guid fineId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tenant-scope-lu id-üzərindən oxu. SQL-də <c>WHERE f.id = @id AND f.tenant_id = @tenantId</c>
    /// (Root scope halında tenant filter atılır — vendor cross-tenant sorğu üçün).
    /// <para>
    /// <b>Default impl:</b> köhnə tenant-siz metoda düşür — test/in-memory adapter-ləri override
    /// etməyə məcbur DEYİL. Real Postgres adapter-i (<c>SupabaseFineRepository</c>) override edir.
    /// </para>
    /// </summary>
    Task<Fine?> GetByIdAsync(TenantScope tenantScope, Guid fineId, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return GetByIdAsync(fineId, cancellationToken);
#pragma warning restore CS0618
    }

    /// <summary>
    /// Verilmiş idempotency açarı ilə əvvəllər yazılmış cəriməni tapır. Tapılmasa <c>null</c>.
    /// GUI forma açılışında bir açar yaradılır; hər klikdə <see cref="SaveAsync"/> əvəzinə
    /// use case əvvəlcə bunu çağıraraq təkrar-yaradılışı ayıra bilər.
    /// </summary>
    /// <remarks>
    /// <b>Wave 8 B3:</b> köhnə <c>Guid tenantId</c> imzası [Obsolete] — yeni çağırılar
    /// <see cref="FindByIdempotencyKeyAsync(TenantScope, Guid, CancellationToken)"/>-a köçürülməlidir.
    /// </remarks>
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<Fine?> FindByIdempotencyKeyAsync(Guid tenantId, Guid idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tenant-scope-lu idempotentlik axtarışı. Root scope halında bütün tenant-lərdə axtarılır
    /// (vendor cross-tenant reconciliation) — istifadəsi audit izində Master aktoru ilə birgə görünür.
    /// </summary>
    Task<Fine?> FindByIdempotencyKeyAsync(TenantScope tenantScope, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return FindByIdempotencyKeyAsync(tenantScope?.TenantId ?? Guid.Empty, idempotencyKey, cancellationToken);
#pragma warning restore CS0618
    }

    /// <summary>Aylıq İcmalda gözləyən cərimələr (PENDING_REVIEW).</summary>
    /// <remarks>
    /// <b>Wave 8 B3:</b> köhnə <c>Guid tenantId</c> imzası [Obsolete] — yeni çağırılar TenantScope overload-una keç.
    /// </remarks>
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid tenantId, Guid storeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tenant-scope-lu gözləyən cərimələr siyahısı. Root scope halında tenant süzgəci atılır
    /// (vendor cross-tenant icmal) — mağaza filter yenə qüvvədə qalır.
    /// </summary>
    Task<IReadOnlyList<Fine>> ListPendingReviewAsync(TenantScope tenantScope, Guid storeId, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return ListPendingReviewAsync(tenantScope?.TenantId ?? Guid.Empty, storeId, cancellationToken);
#pragma warning restore CS0618
    }

    /// <summary>Cəriməni yaz və ya yenilə. Use case bu çağırışdan SONRA
    /// <see cref="Fine.CollectEvents"/>-i dispatcher-ə göndərməlidir (CLAUDE.md §3).</summary>
    /// <remarks>
    /// <b>Wave 8 B3:</b> köhnə imza [Obsolete] — yeni çağırılar
    /// <see cref="SaveAsync(TenantScope, Fine, CancellationToken)"/>-a keçir; scope aqreqatın
    /// <see cref="Fine.TenantId"/>-si ilə <see cref="KompasOS.Core.Infrastructure.TenantScopedRepositoryBase.AssertTenantMatch"/>
    /// ilə tutuşdurulur (cross-tenant yazma cəhdi fail-closed).
    /// </remarks>
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task SaveAsync(Fine fine, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tenant-scope-lu yazı: repository <c>scope.Assert(fine.TenantId, "fine.save")</c> çağıraraq
    /// aqreqat tenant-ı ilə çağıran scope-un uyğunluğunu yoxlayır (Root scope halında yoxlama atılır).
    /// </summary>
    Task SaveAsync(TenantScope tenantScope, Fine fine, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return SaveAsync(fine, cancellationToken);
#pragma warning restore CS0618
    }
}
