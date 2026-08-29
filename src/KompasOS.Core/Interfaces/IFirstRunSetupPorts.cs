using System;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC bölmə 7 — İlk quraşdırma zamanı işçilərin yaradılması. `create` YOXDUR-`save` DEYİL
/// (Python izahı: `save()` UPDATE-dir, olmayan sətri yaratmır).
/// </summary>
public interface IFirstRunEmployeeWriter
{
    /// <summary>Yeni işçi sətri yaradır və raw password-u həmin porta ötürür (hash-lənmə orada).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task CreateAsync(
        Guid employeeId, Guid tenantId, Guid positionId, string firstName, string lastName,
        Guid? storeId, string username, string? notificationEmail, string rawPassword,
        bool mustChangePassword, CancellationToken ct = default);

    /// <summary>Aktiv Root+CEO sayğacı — <c>_admin_count()</c> güzgüsü.
    /// «Tenant sahibsizdirmi?» sualının cavabıdır — flag sayğacı SƏHVDİR (SETUP-3).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<int> CountActiveExecutivesAsync(Guid tenantId, CancellationToken ct = default);
}

/// <summary>Sihirbazın mağaza yaratması üçün minimal port (`StoreWriter` güzgüsü).</summary>
public interface IFirstRunStoreWriter
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task CreateAsync(
        Guid storeId, Guid tenantId, string code, string name, string brand, string address,
        CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<Guid?> GetIdByCodeAsync(Guid tenantId, string code, CancellationToken ct = default);
}

/// <summary>Sihirbazın rolu tapması üçün minimal port.</summary>
public interface IFirstRunPositionLookup
{
    /// <summary>Rol kodu ilə position ID tap — tapılmasa <c>null</c>.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<Guid?> GetPositionIdByRoleCodeAsync(Guid tenantId, string roleCode, CancellationToken ct = default);
}

/// <summary>SPEC bölmə 7 — özünə-host edilən quraşdırma üçün `license_tenants` sətrini yaradan port.</summary>
public interface ITenantProvisioning
{
    /// <summary>`true` = sətir bu çağırışda yaradıldı; `false` = artıq mövcud idi.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<bool> EnsureSelfHostedTenantAsync(
        Guid tenantId, string name, string contactEmail, CancellationToken ct = default);
}
