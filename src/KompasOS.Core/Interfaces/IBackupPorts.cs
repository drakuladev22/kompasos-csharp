using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Backup;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC bölmə 7 — mövcud nüsxə sətirlərinin siyahısı (<c>backup_records</c>).</summary>
public interface IBackupCatalog
{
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
    Task<BackupRecord> CreateAsync(Guid tenantId, BackupType backupType, CancellationToken ct = default);
    Task RestoreAsync(BackupRecord record, string targetDsn, string confirmation, Guid actorId, CancellationToken ct = default);
}
