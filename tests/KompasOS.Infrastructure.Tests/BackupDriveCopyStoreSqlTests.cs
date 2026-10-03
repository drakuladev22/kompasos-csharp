using KompasOS.Infrastructure.Backup;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Drive anbarının SQL forması. DB-siz — canlı yoxlama Tapşırıq 9-dadır.
/// </summary>
public sealed class BackupDriveCopyStoreSqlTests
{
    /// <summary>
    /// «Gözləyir» qaydası İKİ yerdədir (bax <c>BackupDrivePolicy.StateFor</c>) — götürmə və
    /// xülasə sorğusu EYNİ şərtləri daşımalıdır.
    /// </summary>
    [Theory]
    [InlineData("s.drive_copy_enabled")]
    [InlineData("c.created_at >= s.drive_copy_since")]
    [InlineData("c.drive_file_id IS NULL")]
    [InlineData("c.storage_ref NOT LIKE 'pending://%'")]
    public void Claim_and_summary_use_the_same_pending_rule(string fragment)
    {
        Assert.Contains(fragment, BackupDriveCopyStore.ClaimNextSql, StringComparison.Ordinal);
        Assert.Contains(fragment, BackupDriveCopyStore.SummarySql, StringComparison.Ordinal);
    }

    /// <summary>Review Focus #4 — iki kompüter eyni nüsxəni götürmür.</summary>
    [Fact]
    public void Claiming_skips_rows_another_computer_holds()
    {
        Assert.Contains("FOR UPDATE OF c SKIP LOCKED", BackupDriveCopyStore.ClaimNextSql, StringComparison.Ordinal);
        Assert.Contains("c.drive_claimed_at < now() - @lease", BackupDriveCopyStore.ClaimNextSql, StringComparison.Ordinal);
        Assert.Contains("NOT (c.id = ANY(@skip))", BackupDriveCopyStore.ClaimNextSql, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_statement_is_tenant_filtered()
    {
        foreach (var sql in new[]
                 {
                     BackupDriveCopyStore.SelectSettingsSql, BackupDriveCopyStore.SetEnabledSql,
                     BackupDriveCopyStore.RecordStatesSql, BackupDriveCopyStore.ClaimNextSql,
                     BackupDriveCopyStore.MarkUploadedSql, BackupDriveCopyStore.ReleaseWithErrorSql,
                     BackupDriveCopyStore.SummarySql, BackupDriveCopyStore.DriveRefSql, BackupDriveCopyStore.ReleaseSql,
                 })
            Assert.Contains("tenant_id = @t", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Review Focus #1 — mövcud nüsxə SQL-i `drive_` sütunlarına İSTİNAD ETMİR: 028 tətbiq
    /// olunmayan bazada lokal nüsxə və ekran sınmasın.
    /// </summary>
    [Fact]
    public void Existing_backup_sql_never_mentions_drive_columns()
    {
        foreach (var sql in new[] { TenantBackupService.SelectSettingsSql, TenantBackupService.InsertRecordSql, TenantBackupService.ListForRetentionSql })
            Assert.DoesNotContain("drive_", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Turning_on_twice_does_not_move_the_start() =>
        Assert.Contains("WHEN @on AND NOT drive_copy_enabled", BackupDriveCopyStore.SetEnabledSql, StringComparison.Ordinal);
}
