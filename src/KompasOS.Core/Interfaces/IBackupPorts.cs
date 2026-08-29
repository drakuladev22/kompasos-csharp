using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Backup;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC bölmə 7 — mövcud nüsxə sətirlərinin siyahısı (<c>backup_records</c>).</summary>
public interface IBackupCatalog
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<BackupRecord>> ListAvailableAsync(Guid tenantId, int limit, CancellationToken ct = default);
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
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<BackupRecord> CreateAsync(Guid tenantId, BackupType backupType, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task RestoreAsync(BackupRecord record, string targetDsn, string confirmation, Guid actorId, CancellationToken ct = default);
}
