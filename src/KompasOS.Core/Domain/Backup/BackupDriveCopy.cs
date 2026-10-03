namespace KompasOS.Core.Domain.Backup;

/// <summary>Drive-a ikinci nüsxənin bu şirkət üçün mümkünlüyü — ekran açarı buna görə açılır.</summary>
public enum BackupDriveAvailability
{
    /// <summary>Açar açıla bilər.</summary>
    Ready = 0,
    /// <summary>Miqrasiya 028 tətbiq olunmayıb — lokal nüsxə işləyir, Drive hissəsi yox.</summary>
    MigrationMissing = 1,
    /// <summary>Şirkətin aktiv Google Drive bağlantısı yoxdur.</summary>
    NoConnection = 2,
    /// <summary>Bu quraşdırmada Google Cloud OAuth klienti qurulmayıb.</summary>
    NotConfigured = 3,
}

/// <summary>Bir nüsxənin Drive vəziyyəti — HESABLANIR, bazada ayrıca sütun deyil (spec §5).</summary>
public enum BackupDriveCopyState
{
    NotRequested = 0,
    Pending = 1,
    Uploaded = 2,
}

/// <summary>Ekranın Drive bölməsi: mümkünlük, açar, qoşulu hesab.</summary>
public sealed record BackupDriveStatus(BackupDriveAvailability Availability, bool Enabled, string? AccountEmail)
{
    public bool CanEnable => Availability == BackupDriveAvailability.Ready;

    /// <summary>Açar niyə açıla bilmir — istifadəçi dilində; mümkündürsə <c>null</c>.</summary>
    public string? ReasonAz => Availability switch
    {
        BackupDriveAvailability.Ready => null,
        BackupDriveAvailability.MigrationMissing =>
            "Drive nüsxəsi üçün 028 miqrasiyası tətbiq olunmayıb — Root panelində «Miqrasiyaları tətbiq et».",
        BackupDriveAvailability.NoConnection =>
            "Şirkətin işlək Google Drive bağlantısı yoxdur (qoşulmayıb, kvota dolub və ya razılıq geri alınıb) — «Drive» bölməsinə baxın.",
        _ => "Google Drive inteqrasiyası bu quraşdırmada qurulmayıb (Google Cloud OAuth klienti yoxdur).",
    };
}

/// <summary>Bir nüsxə sətrinin Drive vəziyyəti (ekran üçün).</summary>
public sealed record BackupDriveRecordState(
    Guid RecordId, BackupDriveCopyState State, DateTimeOffset? UploadedAt, string? LastError);

/// <summary>Drive-da təzə nüsxə yoxdur — bildiriş üçün.</summary>
public sealed record BackupDriveOverdue(DateTimeOffset OldestPendingCreatedAt, string? LastError);

/// <summary>Bir yükləmə turunun nəticəsi.</summary>
public sealed record BackupDriveTourResult(int Uploaded, int Failed, BackupDriveOverdue? Overdue)
{
    public static BackupDriveTourResult Nothing { get; } = new(0, 0, null);
}

/// <summary>
/// Drive-a ikinci nüsxənin SAF qaydaları. Vaxt çağırandan gəlir (TIME-1), yəni deterministikdir.
/// </summary>
public static class BackupDrivePolicy
{
    /// <summary>
    /// Götürmə müddəti. <b>Root parametri DEYİL</b> (CLAUDE.md §5): ölmüş prosesin götürdüyü
    /// nüsxəni azad etmənin tərifidir; Root azaltsa yükləmə hələ davam edərkən ikinci kompüter
    /// eyni faylı götürüb ikinci dəfə yükləyərdi.
    /// </summary>
    public static readonly TimeSpan ClaimLease = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Bir turda şirkət başına ən çox bu qədər nüsxə. <b>Root parametri DEYİL</b>: gecə işçisinin
    /// bir turunun sərhədidir (kompüter saatlarla tutulmasın); qalanı növbəti turda gedir.
    /// </summary>
    public const int MaxUploadsPerTour = 3;

    /// <summary>Drive-da bağlantının kök qovluğunun içindəki qovluq.</summary>
    public const string FolderName = "Ehtiyat nüsxələr";

    /// <summary>
    /// Nüsxə Drive-a gözləyirmi. <b>Qayda İKİ yerdədir</b>: burada (ekran) və götürmə SQL-ində
    /// (<c>BackupDriveCopyStore.ClaimNextSql</c>) — <c>BackupDriveCopyStoreSqlTests</c> ikisini tutuşdurur.
    /// </summary>
    public static BackupDriveCopyState StateFor(
        bool enabled, DateTimeOffset? enabledSince, DateTimeOffset createdAt, string? driveFileId)
    {
        if (!string.IsNullOrEmpty(driveFileId)) return BackupDriveCopyState.Uploaded;
        return enabled && enabledSince is DateTimeOffset since && createdAt >= since
            ? BackupDriveCopyState.Pending
            : BackupDriveCopyState.NotRequested;
    }

    /// <summary>
    /// Drive-da TƏZƏ nüsxə yoxdur: ən köhnə gözləyən nüsxə <see cref="BackupSchedule.StaleAfter"/>-dən
    /// köhnədir VƏ ən yeni yüklənmiş nüsxə də o qədər köhnədir (və ya yoxdur).
    /// <para>
    /// <b>Niyə ikinci şərt:</b> fayl yalnız sönülü kompüterdə olan köhnə bir nüsxə ilişə bilər —
    /// ondan yeniləri Drive-a çatırsa, Drive-da təzə nüsxə VAR və bu, bildiriş deyil. Lokal
    /// <c>IsStale</c> də sonuncu uğura baxır, ilişmiş köhnə cəhdə yox.
    /// </para>
    /// </summary>
    public static bool IsOverdue(
        DateTimeOffset? newestUploadedCreatedAt, DateTimeOffset? oldestPendingCreatedAt, DateTimeOffset nowUtc)
    {
        if (oldestPendingCreatedAt is not DateTimeOffset pending) return false;
        if (nowUtc - pending <= BackupSchedule.StaleAfter) return false;
        return newestUploadedCreatedAt is not DateTimeOffset uploaded
               || nowUtc - uploaded > BackupSchedule.StaleAfter;
    }

    /// <summary>Sətir nişanının mətni; Drive tələb olunmayıbsa boş.</summary>
    public static string DescribeAz(BackupDriveRecordState? state)
    {
        if (state is null) return string.Empty;
        return state.State switch
        {
            BackupDriveCopyState.Uploaded => "Drive-da var",
            BackupDriveCopyState.Pending when !string.IsNullOrWhiteSpace(state.LastError) =>
                $"Drive: yüklənmədi — {state.LastError}",
            BackupDriveCopyState.Pending => "Drive-a yüklənməyi gözləyir",
            _ => string.Empty,
        };
    }
}
