using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC bölmə 7 — İlk quraşdırma zamanı işçilərin yaradılması. `create` YOXDUR-`save` DEYİL
/// (Python izahı: `save()` UPDATE-dir, olmayan sətri yaratmır).
/// <para>
/// <b>Wave 9 Batch B qeydi:</b> First-run sihirbazı sistem bootstrap-i olduğuna görə tenant
/// scope hələ mövcud olmaya bilər. Bu portlar Root scope altında icra olunur —
/// adapter <c>tenant_id</c> parametrini artıq argument kimi qəbul edir, GUC-un yalnız
/// diaqnostik təsiri olur.
/// </para>
/// </summary>
public interface IFirstRunEmployeeWriter
{
    /// <summary>Yeni işçi sətri yaradır və raw password-u həmin porta ötürür (hash-lənmə orada).</summary>
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task CreateAsync(
        Guid employeeId, Guid tenantId, Guid positionId, string firstName, string lastName,
        Guid? storeId, string username, string? notificationEmail, string rawPassword,
        bool mustChangePassword, CancellationToken ct = default);

    Task CreateAsync(
        TenantScope tenantScope,
        Guid employeeId, Guid tenantId, Guid positionId, string firstName, string lastName,
        Guid? storeId, string username, string? notificationEmail, string rawPassword,
        bool mustChangePassword, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return CreateAsync(employeeId, tenantId, positionId, firstName, lastName,
            storeId, username, notificationEmail, rawPassword, mustChangePassword, ct);
#pragma warning restore CS0618
    }

    /// <summary>Aktiv Root+CEO sayğacı — <c>_admin_count()</c> güzgüsü.
    /// «Tenant sahibsizdirmi?» sualının cavabıdır — flag sayğacı SƏHVDİR (SETUP-3).</summary>
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<int> CountActiveExecutivesAsync(Guid tenantId, CancellationToken ct = default);

    Task<int> CountActiveExecutivesAsync(TenantScope tenantScope, Guid tenantId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return CountActiveExecutivesAsync(tenantId, ct);
#pragma warning restore CS0618
    }
}

/// <summary>Sihirbazın mağaza yaratması üçün minimal port (`StoreWriter` güzgüsü).</summary>
public interface IFirstRunStoreWriter
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task CreateAsync(
        Guid storeId, Guid tenantId, string code, string name, string brand, string address,
        CancellationToken ct = default);

    Task CreateAsync(
        TenantScope tenantScope,
        Guid storeId, Guid tenantId, string code, string name, string brand, string address,
        CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return CreateAsync(storeId, tenantId, code, name, brand, address, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<Guid?> GetIdByCodeAsync(Guid tenantId, string code, CancellationToken ct = default);

    Task<Guid?> GetIdByCodeAsync(TenantScope tenantScope, Guid tenantId, string code, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetIdByCodeAsync(tenantId, code, ct);
#pragma warning restore CS0618
    }
}

/// <summary>Sihirbazın rolu tapması üçün minimal port.</summary>
public interface IFirstRunPositionLookup
{
    /// <summary>Rol kodu ilə position ID tap — tapılmasa <c>null</c>.</summary>
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<Guid?> GetPositionIdByRoleCodeAsync(Guid tenantId, string roleCode, CancellationToken ct = default);

    Task<Guid?> GetPositionIdByRoleCodeAsync(TenantScope tenantScope, Guid tenantId, string roleCode, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetPositionIdByRoleCodeAsync(tenantId, roleCode, ct);
#pragma warning restore CS0618
    }
}

/// <summary>
/// SPEC bölmə 7 — özünə-host edilən quraşdırma üçün `license_tenants` sətrini yaradan port.
/// <para>
/// <b>Wave 9 Batch B qeydi:</b> tenant sətrini YARADAN çağırışdır — məhz burada scope yenicə
/// yaradılır, bir səviyyə YUXARIDA istifadə oluna bilər. TenantScope overload-u yalnız
/// diaqnostik məqsədlə mövcuddur; scope Root olmalıdır (aksi halda «tenant tenant yaradır» loop).
/// </para>
/// </summary>
public interface ITenantProvisioning
{
    /// <summary>`true` = sətir bu çağırışda yaradıldı; `false` = artıq mövcud idi.</summary>
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<bool> EnsureSelfHostedTenantAsync(
        Guid tenantId, string name, string contactEmail, CancellationToken ct = default);

    Task<bool> EnsureSelfHostedTenantAsync(
        TenantScope tenantScope,
        Guid tenantId, string name, string contactEmail, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return EnsureSelfHostedTenantAsync(tenantId, name, contactEmail, ct);
#pragma warning restore CS0618
    }
}
