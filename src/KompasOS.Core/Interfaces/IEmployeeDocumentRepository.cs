using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 7 — <see cref="EmployeeDocument"/> aqreqatı üçün repository portu.
/// <para>
/// <b>Bloklayıcı sənəd oxusu ayrılıb:</b> <see cref="ListBlockingForEmployeeAsync(TenantScope, Guid, CancellationToken)"/>
/// yalnız <c>is_active=TRUE AND is_blocking=TRUE</c> sətrləri qaytarır —
/// <c>idx_employee_documents_blocking</c> indeksinin oxu tərəfi.
/// </para>
/// <remarks>
/// <b>Wave 9 Batch B:</b> köhnə <c>Guid tenantId</c> imzaları <see cref="ObsoleteAttribute"/>-dir —
/// çağırılar <see cref="TenantScope"/> overload-una köçürülməlidir (SEC-008, TENANT_ISOLATION_ANALYSIS §2.2).
/// </remarks>
/// </summary>
public interface IEmployeeDocumentRepository
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<EmployeeDocument?> GetByIdAsync(Guid tenantId, Guid documentId, CancellationToken ct = default);

    /// <summary>Tenant-scope-lu id-üzərindən oxu (Root scope halında tenant süzgəci atılır).</summary>
    Task<EmployeeDocument?> GetByIdAsync(TenantScope tenantScope, Guid documentId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetByIdAsync(tenantScope?.TenantId ?? Guid.Empty, documentId, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<EmployeeDocument>> ListForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);

    Task<IReadOnlyList<EmployeeDocument>> ListForEmployeeAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListForEmployeeAsync(tenantScope?.TenantId ?? Guid.Empty, employeeId, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<EmployeeDocument>> ListBlockingForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);

    Task<IReadOnlyList<EmployeeDocument>> ListBlockingForEmployeeAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListBlockingForEmployeeAsync(tenantScope?.TenantId ?? Guid.Empty, employeeId, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<EmployeeDocument>> ListExpiringAsync(Guid tenantId, DateOnly asOf, int windowDays, CancellationToken ct = default);

    Task<IReadOnlyList<EmployeeDocument>> ListExpiringAsync(TenantScope tenantScope, DateOnly asOf, int windowDays, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListExpiringAsync(tenantScope?.TenantId ?? Guid.Empty, asOf, windowDays, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    Task SaveAsync(EmployeeDocument document, CancellationToken ct = default);

    /// <summary>
    /// Tenant-scope-lu yazı: adapter <c>AssertTenantMatch(scope, document.TenantId, "employee_document.save")</c>
    /// çağırır — Root scope halında yoxlama sükutla keçir (vendor cross-tenant yazma icazəlidir).
    /// </summary>
    Task SaveAsync(TenantScope tenantScope, EmployeeDocument document, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveAsync(document, ct);
#pragma warning restore CS0618
    }
}
