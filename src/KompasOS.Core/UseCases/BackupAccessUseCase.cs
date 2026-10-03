using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 7 / Faza 5.1 — «Ehtiyat Nüsxə» ekranının səlahiyyət qapısı
/// (Python <c>backup_access.py</c> köçürməsi).
/// <para>
/// <b>Niyə ayrı qat:</b> gecə nüsxəsi (<c>BackupSchedulerWorker</c>) insan aktoru olmadan
/// işləyir — orada səlahiyyət yoxlaması OLMAMALIDIR. Ekrandan gələn hər əməliyyat isə insan
/// qərarıdır və <see cref="Permission.CanManageBackups"/> tələb edir.
/// </para>
/// <para>
/// <b>İki qat:</b> flag qatı (<see cref="Permission.CanManageBackups"/>) YETƏRLİDİR,
/// rol qatı (Root/CEO) DEFANS-İN-DEPTH üçün AÇIQ saxlanılır — CEO müştərinin ən yüksək
/// hesabıdır və <c>Root</c>-un köməyi olmadan öz nüsxəsini idarə etməlidir.
/// </para>
/// <para>
/// <b>Bərpa BU MƏRHƏLƏDƏ YOXDUR</b> (sahibin qərarı, 2026-09-27: «əvvəl nüsxə, sonra bərpa»).
/// Köhnə <c>RestoreAsync</c> yalnız <c>restored_at</c>-ı möhürləyirdi və ekran «bərpa qərarı
/// yazıldı» deyirdi — bir sətir də qayıtmırdı. Saxta yol silinib; bərpa yeni bazaya
/// yükləmə kimi baza keçidi ilə birlikdə gələcək.
/// </para>
/// </summary>
public sealed class BackupAccessUseCase
{
    /// <summary>FALLBACK — həqiqi mənbə <c>system_limits</c>: <c>BACKUP_HISTORY_PAGE_SIZE</c>.</summary>
    public const int DefaultHistoryLimit = 20;

    private readonly IBackupCatalog _catalog;
    private readonly IBackupOperations _operations;
    private readonly IBackupSetup _setup;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    /// <summary>
    /// Drive-a ikinci nüsxə — OPSİONAL: test və Drive-sız quraşdırma onsuz qurulur; yoxdursa
    /// status <see cref="BackupDriveAvailability.NotConfigured"/>, ekranda açar deaktivdir.
    /// </summary>
    private readonly IBackupDriveCopy? _drive;

    public BackupAccessUseCase(
        IBackupCatalog catalog, IBackupOperations operations, IBackupSetup setup,
        IServerClock clock, IAuditLog audit, IBackupDriveCopy? drive = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _setup = setup ?? throw new ArgumentNullException(nameof(setup));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _drive = drive;
    }

    /// <summary>
    /// Ekranın başlığı: quraşdırma, qovluğun BU kompüterdən əlçatanlığı, sonuncu nəticə və
    /// «nüsxə köhnəlib» xəbərdarlığı.
    /// </summary>
    public async Task<BackupStatus> GetStatusAsync(Guid tenantId, Employee actor, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        Require(actor, now);
        var settings = await _setup.GetSettingsAsync(TenantScope.Create(tenantId), ct).ConfigureAwait(false);
        if (settings is null) return new BackupStatus(null, null, IsStale: true);
        var probe = await _setup.ProbeFolderAsync(settings.FolderPath, tenantId, ct).ConfigureAwait(false);
        return new BackupStatus(settings, probe, BackupSchedule.IsStale(now, settings.LastSuccessAt));
    }

    /// <summary>Mövcud nüsxələr — ən yenidən köhnəyə, faylın bu kompüterdən vəziyyəti ilə.</summary>
    /// <param name="localOffset">
    /// Etiket («Bu gün», «Dünən») üçün yerli vaxt fərqi. <b>Niyə lazımdır:</b> etiket UTC tarixi ilə
    /// hesablananda Bakıda (UTC+4) 03:00-da alınan gecə nüsxəsi UTC ilə ƏVVƏLKİ günə düşür və hər
    /// səhər təzə nüsxə «Dünən» görünürdü (canlı yoxlama 2026-09-28). Domen yerli saat qurşağını
    /// bilmir — fərqi ekran verir. Saxlama müddəti (<see cref="RestorePoint.IsExpired"/>) isə UTC-də
    /// qalır: o, server tərəfindəki <c>CURRENT_DATE</c> ilə eyni ölçüdür.
    /// </param>
    public async Task<IReadOnlyList<RestorePoint>> RestorePointsAsync(
        Guid tenantId, Employee actor, int limit = DefaultHistoryLimit, TimeSpan localOffset = default,
        CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        Require(actor, now);

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var localToday = DateOnly.FromDateTime(now.ToOffset(localOffset).DateTime);
        var records = await _catalog.ListAvailableAsync(TenantScope.Create(tenantId), limit, ct).ConfigureAwait(false);
        var states = await _operations.InspectFilesAsync(records, ct).ConfigureAwait(false);
        var drive = _drive is null || records.Count == 0
            ? null
            : await _drive.GetRecordStatesAsync(TenantScope.Create(tenantId), records.Select(r => r.Id).ToList(), ct)
                .ConfigureAwait(false);
        var points = new List<RestorePoint>(records.Count);
        foreach (var r in records)
        {
            var localCreated = r.CreatedAt.ToOffset(localOffset);
            var label = $"{LabelFor(DateOnly.FromDateTime(localCreated.DateTime), localToday)} · {localCreated:HH:mm}";
            var state = states.TryGetValue(r.Id, out var s) ? s : BackupFileState.Missing;
            points.Add(new RestorePoint(r, label, r.IsExpiredOn(today), state,
                drive is not null && drive.TryGetValue(r.Id, out var d) ? d : null));
        }
        return points;
    }

    /// <summary>İlk quraşdırma — qovluq + bərpa şifrəsi.</summary>
    public async Task<BackupSettings> ConfigureAsync(
        Guid tenantId, Employee actor, string folderPath, string recoveryPassword, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        Require(actor, now);
        RequireFolder(folderPath);
        if (BackupRecoveryPasswordPolicy.Describe(recoveryPassword) is { } problem)
            throw new ArgumentException(problem, nameof(recoveryPassword));

        var settings = await _setup.ConfigureAsync(scope, folderPath.Trim(), recoveryPassword, actor.Id, ct)
            .ConfigureAwait(false);
        await _audit.WriteAsync("backup.configured", actor.Id, scope, ct).ConfigureAwait(false);
        return settings;
    }

    public async Task<BackupSettings> ChangeFolderAsync(
        Guid tenantId, Employee actor, string folderPath, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        Require(actor, now);
        RequireFolder(folderPath);

        var settings = await _setup.ChangeFolderAsync(scope, folderPath.Trim(), actor.Id, ct).ConfigureAwait(false);
        await _audit.WriteAsync("backup.folder_changed", actor.Id, scope, ct).ConfigureAwait(false);
        return settings;
    }

    public async Task ChangePasswordAsync(
        Guid tenantId, Employee actor, string currentPassword, string newPassword, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        Require(actor, now);
        if (BackupRecoveryPasswordPolicy.Describe(newPassword) is { } problem)
            throw new ArgumentException(problem, nameof(newPassword));

        try
        {
            await _setup.ChangePasswordAsync(scope, currentPassword, newPassword, actor.Id, ct).ConfigureAwait(false);
        }
        catch (BackupWrongPasswordException)
        {
            // Səhv cəhd izsiz qalmır — şifrəni təxmin etmə cəhdi audit hadisəsidir.
            await _audit.WriteAsync("backup.password_change.wrong_password", actor.Id, scope, ct).ConfigureAwait(false);
            throw;
        }
        await _audit.WriteAsync("backup.password_changed", actor.Id, scope, ct).ConfigureAwait(false);
    }

    /// <summary>«İndi Nüsxə Yarat» — gecə nüsxəsindən ƏLAVƏ, bu kompüterdən.</summary>
    public async Task<BackupRecord> CreateNowAsync(Guid tenantId, Employee actor, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            throw new InvalidOperationException("Server vaxtı təsdiqlənmədi — nüsxə alınmır.");
        Require(actor, now);

        var record = await _operations.CreateAsync(scope, BackupType.Manual, ct).ConfigureAwait(false);
        await _audit.WriteAsync("backup.created_manually", actor.Id, scope, ct).ConfigureAwait(false);
        return record;
    }

    /// <summary>Faylın tam yoxlaması — bərpa şifrəsi ilə açılır, heç nə yazılmır.</summary>
    public async Task<BackupVerification> VerifyAsync(
        Guid tenantId, Employee actor, BackupRecord record, string recoveryPassword, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        var scope = TenantScope.Create(tenantId);
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        Require(actor, now);

        try
        {
            var result = await _operations.VerifyAsync(scope, record, recoveryPassword, ct).ConfigureAwait(false);
            await _audit.WriteAsync(result.IsIntact ? "backup.verified" : "backup.verify_failed", actor.Id, scope, ct)
                .ConfigureAwait(false);
            return result;
        }
        catch (BackupWrongPasswordException)
        {
            await _audit.WriteAsync("backup.verify.wrong_password", actor.Id, scope, ct).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Ekranın Drive bölməsi: açar, hesab, açıla bilmirsə səbəb.</summary>
    public async Task<BackupDriveStatus> GetDriveStatusAsync(Guid tenantId, Employee actor, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        Require(actor, now);
        return _drive is null
            ? new BackupDriveStatus(BackupDriveAvailability.NotConfigured, Enabled: false, AccountEmail: null)
            : await _drive.GetStatusAsync(TenantScope.Create(tenantId), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// «Drive-a da yüklə» açarı.
    /// <para>
    /// <b>Açmaq yalnız Drive hazır olanda</b> (səbəb istifadəçi dilində qayıdır); <b>bağlamaq
    /// HƏMİŞƏ mümkündür</b> — bağlantı itsə və ya Google tərəfi pozulsa belə operator yükləməni
    /// dayandıra bilməlidir.
    /// </para>
    /// </summary>
    public async Task SetDriveCopyAsync(Guid tenantId, Employee actor, bool enabled, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        Require(actor, now);
        if (_drive is null)
            throw new InvalidOperationException("Google Drive inteqrasiyası bu quraşdırmada yoxdur.");

        if (enabled)
        {
            var status = await _drive.GetStatusAsync(scope, ct).ConfigureAwait(false);
            if (!status.CanEnable)
                throw new InvalidOperationException(status.ReasonAz ?? "Drive nüsxəsi açıla bilmir.");
        }

        await _drive.SetEnabledAsync(scope, enabled, ct).ConfigureAwait(false);
        await _audit.WriteAsync(enabled ? "backup.drive_copy.enabled" : "backup.drive_copy.disabled", actor.Id, scope, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Gözləyən nüsxələri indi yükləyir («İndi Nüsxə Yarat»-dan və açar açılandan sonra).
    /// Səlahiyyət yoxlanılır — ekran əməliyyatıdır; gecə işçisi portu birbaşa çağırır.
    /// </summary>
    public async Task<BackupDriveTourResult> UploadToDriveNowAsync(Guid tenantId, Employee actor, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        Require(actor, now);
        return _drive is null
            ? BackupDriveTourResult.Nothing
            : await _drive.UploadPendingAsync(TenantScope.Create(tenantId), ct).ConfigureAwait(false);
    }

    private static void Require(Employee actor, DateTimeOffset now)
    {
        if (actor is null) throw new ArgumentNullException(nameof(actor));
        if (!actor.HasPermission(Permission.CanManageBackups, now))
            throw new UnauthorizedAccessException("«can_manage_backups» səlahiyyəti yoxdur.");

        var role = actor.Position.EffectiveSystemRole;
        if (role != SystemRole.Root && role != SystemRole.Ceo)
            throw new UnauthorizedAccessException(
                "Ehtiyat nüsxə YALNIZ Root və ya CEO tərəfindən idarə edilə bilər (SPEC bölmə 7).");
    }

    private static void RequireFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            throw new ArgumentException("Nüsxə qovluğu seçilməyib.", nameof(folderPath));
    }

    private static string LabelFor(DateOnly createdOn, DateOnly today)
    {
        var delta = today.DayNumber - createdOn.DayNumber;
        if (delta <= 0) return "Bu gün";
        if (delta == 1) return "Dünən";
        return $"{createdOn:dd.MM.yyyy} ({delta} gün əvvəl)";
    }
}

/// <summary>Bir nüsxə sətri + faylın bu kompüterdən vəziyyəti + Drive vəziyyəti (Drive yoxdursa <c>null</c>).</summary>
public sealed record RestorePoint(
    BackupRecord Record, string LabelAz, bool IsExpired,
    BackupFileState FileState = BackupFileState.Present, BackupDriveRecordState? Drive = null)
{
    public double SizeMb => Math.Round(Record.SizeBytes / (1024.0 * 1024.0), 1);
}

/// <summary>Ekranın başlıq vəziyyəti. <paramref name="Settings"/> <c>null</c> — quraşdırılmayıb.</summary>
public sealed record BackupStatus(BackupSettings? Settings, BackupFolderProbe? Folder, bool IsStale)
{
    public bool IsConfigured => Settings is not null;
}
