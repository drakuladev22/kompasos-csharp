using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Ehtiyat nüsxənin Google Drive-a ikinci nüsxəsi (spec 2026-10-03).
/// <para>
/// <b>Niyə port:</b> «İndi Nüsxə Yarat»-dan sonrakı yükləmə use-case-dən başlayır; use-case
/// Infrastructure-a (Drive HTTP, SQL) birbaşa bağlana bilməz (CLAUDE.md §3).
/// </para>
/// <para>
/// <b>Miqrasiya 028 yoxdursa</b> implementasiya istisna ATMIR: status
/// <see cref="BackupDriveAvailability.MigrationMissing"/>, sətir vəziyyətləri boş, tur heç nə
/// etmir — lokal nüsxə Drive hissəsindən asılı deyil.
/// </para>
/// </summary>
public interface IBackupDriveCopy
{
    Task<BackupDriveStatus> GetStatusAsync(TenantScope tenantScope, CancellationToken ct = default);

    /// <summary>Verilən nüsxələrin Drive vəziyyəti; sətri olmayan nüsxə lüğətə düşmür.</summary>
    Task<IReadOnlyDictionary<Guid, BackupDriveRecordState>> GetRecordStatesAsync(
        TenantScope tenantScope, IReadOnlyCollection<Guid> recordIds, CancellationToken ct = default);

    /// <exception cref="BackupNotConfiguredException">Nüsxə quraşdırılmayıb.</exception>
    Task SetEnabledAsync(TenantScope tenantScope, bool enabled, CancellationToken ct = default);

    /// <summary>
    /// Bir tur: gözləyən nüsxələri (ən yenidən, ən çox <see cref="BackupDrivePolicy.MaxUploadsPerTour"/>)
    /// götürüb yükləyir. Yükləmə xətası istisna DEYİL — nüsxənin sətrinə yazılır.
    /// </summary>
    Task<BackupDriveTourResult> UploadPendingAsync(TenantScope tenantScope, CancellationToken ct = default);
}
