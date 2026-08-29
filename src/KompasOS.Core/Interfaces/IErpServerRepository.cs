using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Erp;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC bölmə 7 — `erp_servers` cədvəli portu.</summary>
public interface IErpServerRepository
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<ErpServer>> ListAsync(Guid tenantId, CancellationToken ct = default);

    Task<IReadOnlyList<ErpServer>> ListAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListAsync(tenantScope?.TenantId ?? Guid.Empty, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<ErpServer?> GetAsync(Guid tenantId, Guid serverId, CancellationToken ct = default);

    Task<ErpServer?> GetAsync(TenantScope tenantScope, Guid serverId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetAsync(tenantScope?.TenantId ?? Guid.Empty, serverId, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    Task SaveAsync(ErpServer server, CancellationToken ct = default);

    Task SaveAsync(TenantScope tenantScope, ErpServer server, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveAsync(server, ct);
#pragma warning restore CS0618
    }

    /// <summary>Aktiv sətrin snapshot-unu backup-a köçürür (rollback üçün).</summary>
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task BackupAsync(Guid tenantId, Guid serverId, CancellationToken ct = default);

    Task BackupAsync(TenantScope tenantScope, Guid serverId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return BackupAsync(tenantScope?.TenantId ?? Guid.Empty, serverId, ct);
#pragma warning restore CS0618
    }

    /// <summary>Sonuncu backup-ı bərpa edir. Uğursuzsa <c>null</c> (backup yoxdur).</summary>
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<ErpServer?> RestoreLastBackupAsync(Guid tenantId, Guid serverId, Guid actorId, DateTimeOffset atUtc, CancellationToken ct = default);

    Task<ErpServer?> RestoreLastBackupAsync(
        TenantScope tenantScope, Guid serverId, Guid actorId, DateTimeOffset atUtc, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return RestoreLastBackupAsync(tenantScope?.TenantId ?? Guid.Empty, serverId, actorId, atUtc, ct);
#pragma warning restore CS0618
    }
}

/// <summary>
/// SPEC bölmə 7 — 1C bağlantı testi Strategy Pattern (Infrastructure impl-i).
/// <para>
/// Test nəticəsi çağırandan qəbul EDİLMİR — use case özü işlədir (Python izahı).
/// Bağlantı testi tenant sirri (parol) daşımır — draft aqreqat özü tenant ID-ni daşıyır.
/// </para>
/// </summary>
public interface IErpConnectionTester
{
    Task<ErpConnectionTestResult> TestAsync(ErpServer draft, CancellationToken ct = default);
}

public sealed record ErpConnectionTestResult(bool Ok, string Message, string? Detail = null);
