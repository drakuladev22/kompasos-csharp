using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Erp;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC bölmə 7 — `erp_servers` cədvəli portu.</summary>
public interface IErpServerRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<ErpServer>> ListAsync(Guid tenantId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<ErpServer?> GetAsync(Guid tenantId, Guid serverId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(ErpServer server, CancellationToken ct = default);

    /// <summary>Aktiv sətrin snapshot-unu backup-a köçürür (rollback üçün).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task BackupAsync(Guid tenantId, Guid serverId, CancellationToken ct = default);

    /// <summary>Sonuncu backup-ı bərpa edir. Uğursuzsa <c>null</c> (backup yoxdur).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<ErpServer?> RestoreLastBackupAsync(Guid tenantId, Guid serverId, Guid actorId, DateTimeOffset atUtc, CancellationToken ct = default);
}

/// <summary>
/// SPEC bölmə 7 — 1C bağlantı testi Strategy Pattern (Infrastructure impl-i).
/// <para>
/// Test nəticəsi çağırandan qəbul EDİLMİR — use case özü işlədir (Python izahı).
/// </para>
/// </summary>
public interface IErpConnectionTester
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<ErpConnectionTestResult> TestAsync(ErpServer draft, CancellationToken ct = default);
}

public sealed record ErpConnectionTestResult(bool Ok, string Message, string? Detail = null);
