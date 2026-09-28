using System;

namespace KompasOS.Core.Domain.Backup;

/// <summary>
/// SPEC v1 bölmə 7 / Faza 5.1 — Python <c>backup_access.py</c> köçürməsi.
/// Yaradılmış ehtiyat nüsxə sətri (aqreqat deyil — <c>NightlyBackupService</c>
/// infrastruktur qatı bunu yazır, use case üstündə yalnız icazə qapısını qurur).
/// </summary>
public sealed class BackupRecord
{
    public BackupRecord(
        Guid id, Guid tenantId, string storageRef, long sizeBytes,
        string checksum, BackupType backupType, DateTimeOffset createdAt,
        int retentionDays)
    {
        if (string.IsNullOrWhiteSpace(storageRef))
            throw new ArgumentException("Saxlama istinadı boş ola bilməz.", nameof(storageRef));
        if (sizeBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(sizeBytes), "Ölçü mənfi ola bilməz.");
        if (string.IsNullOrWhiteSpace(checksum))
            throw new ArgumentException("Checksum boş ola bilməz.", nameof(checksum));
        if (createdAt.Offset != TimeSpan.Zero)
            throw new ArgumentException("Yaradılış vaxtı UTC ofsetlə verilməlidir.", nameof(createdAt));
        if (retentionDays < 0)
            throw new ArgumentOutOfRangeException(nameof(retentionDays), "Saxlama müddəti mənfi ola bilməz.");

        Id = id;
        TenantId = tenantId;
        StorageRef = storageRef.Trim();
        SizeBytes = sizeBytes;
        Checksum = checksum.Trim();
        BackupType = backupType;
        CreatedAt = createdAt;
        RetentionDays = retentionDays;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public string StorageRef { get; }
    public long SizeBytes { get; }
    public string Checksum { get; }
    public BackupType BackupType { get; }
    public DateTimeOffset CreatedAt { get; }
    public int RetentionDays { get; }

    /// <summary>Saxlama müddəti keçib?</summary>
    public bool IsExpiredOn(DateOnly today)
    {
        var createdDay = DateOnly.FromDateTime(CreatedAt.UtcDateTime);
        return today.DayNumber - createdDay.DayNumber > RetentionDays;
    }
}

public enum BackupType
{
    Nightly = 0,
    Manual = 1,

    /// <summary>
    /// Sxem miqrasiyasından ƏVVƏL alınmış nüsxə — bazanın <c>backup_type</c> məhdudiyyətində
    /// mövcuddur (<c>PRE_MIGRATION</c>). KompasOS mühərriki onu yaratmır, amma belə sətir varsa
    /// siyahı çökməməli, göstərilməlidir.
    /// </summary>
    PreMigration = 2,
}
