using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC bölmə 7 — mövcud nüsxə sətirlərinin siyahısı (<c>backup_records</c>).</summary>
public interface IBackupCatalog
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<BackupRecord>> ListAvailableAsync(Guid tenantId, int limit, CancellationToken ct = default);

    Task<IReadOnlyList<BackupRecord>> ListAvailableAsync(TenantScope tenantScope, int limit, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListAvailableAsync(tenantScope?.TenantId ?? Guid.Empty, limit, ct);
#pragma warning restore CS0618
    }
}

/// <summary>
/// SPEC bölmə 7 — <c>NightlyBackupService</c>-in use case tərəfindən oxunan hissəsi.
/// <para>
/// <b>«Confirmation» use case-də yoxlanmır:</b> son qapı infrastruktur qatındakı
/// servisdədir və hər çağırış yolunda işləyir. İki yerdə yoxlamaq eyni qaydanın
/// iki nüsxəsini yaradardı (bax Python <c>backup_access.py</c> modul başlığı).
/// </para>
/// </summary>
public interface IBackupOperations
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<BackupRecord> CreateAsync(Guid tenantId, BackupType backupType, CancellationToken ct = default);

    Task<BackupRecord> CreateAsync(TenantScope tenantScope, BackupType backupType, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return CreateAsync(tenantScope?.TenantId ?? Guid.Empty, backupType, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope record.TenantId ilə uyğunlaşdırılır")]
    Task RestoreAsync(BackupRecord record, string targetDsn, string confirmation, Guid actorId, CancellationToken ct = default);

    Task RestoreAsync(TenantScope tenantScope, BackupRecord record, string targetDsn, string confirmation, Guid actorId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return RestoreAsync(record, targetDsn, confirmation, actorId, ct);
#pragma warning restore CS0618
    }
}
