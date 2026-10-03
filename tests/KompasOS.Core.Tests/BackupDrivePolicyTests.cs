using KompasOS.Core.Domain.Backup;
using Xunit;

namespace KompasOS.Core.Tests;

public sealed class BackupDrivePolicyTests
{
    private static readonly DateTimeOffset Since = new(2026, 10, 3, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 10, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_file_id_means_uploaded_even_if_the_switch_is_off_now() =>
        Assert.Equal(BackupDriveCopyState.Uploaded,
            BackupDrivePolicy.StateFor(enabled: false, Since, Since.AddDays(1), "F1"));

    [Fact]
    public void A_backup_after_the_switch_was_turned_on_waits_for_drive() =>
        Assert.Equal(BackupDriveCopyState.Pending,
            BackupDrivePolicy.StateFor(enabled: true, Since, Since, driveFileId: null));

    [Fact]
    public void A_backup_older_than_the_switch_is_not_requested() =>
        Assert.Equal(BackupDriveCopyState.NotRequested,
            BackupDrivePolicy.StateFor(enabled: true, Since, Since.AddSeconds(-1), driveFileId: null));

    [Fact]
    public void With_the_switch_off_nothing_waits() =>
        Assert.Equal(BackupDriveCopyState.NotRequested,
            BackupDrivePolicy.StateFor(enabled: false, Since, Since.AddDays(1), driveFileId: null));

    [Fact]
    public void Overdue_when_nothing_fresh_reached_drive_for_more_than_26_hours() =>
        Assert.True(BackupDrivePolicy.IsOverdue(
            newestUploadedCreatedAt: Now.AddDays(-3), oldestPendingCreatedAt: Now.AddDays(-2), nowUtc: Now));

    /// <summary>Köhnə bir nüsxə ilişib, amma Drive-da TƏZƏ nüsxə var — bildiriş yoxdur.</summary>
    [Fact]
    public void A_stuck_old_backup_is_not_an_alarm_while_fresh_copies_arrive() =>
        Assert.False(BackupDrivePolicy.IsOverdue(
            newestUploadedCreatedAt: Now.AddHours(-2), oldestPendingCreatedAt: Now.AddDays(-5), nowUtc: Now));

    [Fact]
    public void A_young_pending_backup_is_not_overdue() =>
        Assert.False(BackupDrivePolicy.IsOverdue(
            newestUploadedCreatedAt: null, oldestPendingCreatedAt: Now.AddHours(-3), nowUtc: Now));

    [Fact]
    public void Nothing_pending_is_never_overdue() =>
        Assert.False(BackupDrivePolicy.IsOverdue(Now.AddDays(-10), oldestPendingCreatedAt: null, Now));

    [Fact]
    public void The_row_text_names_the_last_error() =>
        Assert.Equal("Drive: yüklənmədi — kvota dolub",
            BackupDrivePolicy.DescribeAz(new BackupDriveRecordState(Guid.NewGuid(), BackupDriveCopyState.Pending, null, "kvota dolub")));

    [Fact]
    public void A_not_requested_row_has_no_drive_text() =>
        Assert.Equal(string.Empty, BackupDrivePolicy.DescribeAz(null));

    [Fact]
    public void Migration_missing_status_says_which_migration() =>
        Assert.Contains("028", new BackupDriveStatus(BackupDriveAvailability.MigrationMissing, false, null).ReasonAz, StringComparison.Ordinal);
}
