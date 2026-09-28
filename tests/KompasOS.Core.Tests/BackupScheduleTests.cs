using System;
using System.Linq;
using KompasOS.Core.Domain.Backup;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// Gecə nüsxəsinin yuva qaydası və saxlama seçimi. Bakı vaxtı (UTC+4), gecə saatı 03:00.
/// </summary>
public class BackupScheduleTests
{
    private static readonly TimeSpan Baku = TimeSpan.FromHours(4);
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static DateTimeOffset BakuTime(int day, int hour, int minute = 0) =>
        new DateTimeOffset(2026, 9, day, hour, minute, 0, Baku).ToUniversalTime();

    [Fact]
    public void Before_the_nightly_hour_yesterdays_backup_still_counts()
    {
        // 28-i saat 01:00 — yuva 27-si 03:00-dır; 27-si 09:00-da alınmış nüsxə kifayətdir.
        Assert.False(BackupSchedule.IsNightlyDue(BakuTime(28, 1), Baku, 3, BakuTime(27, 9)));
    }

    /// <summary>Kompüterlər gecə sönülüdür — səhər ilk açılan buraxılmış nüsxəni götürür.</summary>
    [Fact]
    public void A_missed_night_is_caught_up_in_the_morning()
    {
        Assert.True(BackupSchedule.IsNightlyDue(BakuTime(28, 9), Baku, 3, BakuTime(27, 9)));
    }

    [Fact]
    public void A_backup_taken_after_todays_slot_satisfies_the_day()
    {
        Assert.False(BackupSchedule.IsNightlyDue(BakuTime(28, 15), Baku, 3, BakuTime(28, 9, 30)));
    }

    [Fact]
    public void A_company_that_never_had_a_backup_is_always_due()
    {
        Assert.True(BackupSchedule.IsNightlyDue(BakuTime(28, 1), Baku, 3, lastSuccessUtc: null));
    }

    [Fact]
    public void The_slot_is_the_local_nightly_hour_in_utc()
    {
        Assert.Equal(BakuTime(28, 3), BackupSchedule.CurrentSlot(BakuTime(28, 10), Baku, 3));
        Assert.Equal(BakuTime(27, 3), BackupSchedule.CurrentSlot(BakuTime(28, 2, 59), Baku, 3));
    }

    [Fact]
    public void Retention_never_goes_below_the_floor_and_never_removes_the_newest()
    {
        var today = new DateOnly(2026, 12, 31);
        var old1 = Record(new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero));
        var old2 = Record(new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero));
        var fresh = Record(new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.Zero));

        // Root 7 gün yazsa belə döşəmə 30-dur: 20 noyabr (41 gün) silinir, 30 dekabr qalır.
        var expired = BackupSchedule.SelectExpired(new[] { old1, old2, fresh }, today, retentionDays: 7, minRetentionDays: 30);
        Assert.Equal(new[] { old1.Id, old2.Id }.OrderBy(x => x), expired.Select(r => r.Id).OrderBy(x => x));

        // Yeganə (köhnə) nüsxə — silinmir: nüsxə alınması dayansa da sonuncu qalmalıdır.
        Assert.Empty(BackupSchedule.SelectExpired(new[] { old1 }, today, 30, 30));
    }

    [Fact]
    public void A_backup_older_than_26_hours_is_stale()
    {
        var now = BakuTime(28, 12);
        Assert.False(BackupSchedule.IsStale(now, now.AddHours(-25)));
        Assert.True(BackupSchedule.IsStale(now, now.AddHours(-27)));
        Assert.True(BackupSchedule.IsStale(now, null));
    }

    [Theory]
    [InlineData("qisa-sifre", false)]
    [InlineData("on-iki-simvol", true)]
    [InlineData(" bosluqla-baslayir", false)]
    public void The_recovery_password_needs_twelve_characters_without_edge_spaces(string password, bool ok)
    {
        Assert.Equal(ok, BackupRecoveryPasswordPolicy.Describe(password) is null);
    }

    private static BackupRecord Record(DateTimeOffset createdAt) =>
        new(Guid.NewGuid(), Tenant, @"D:\x.kbak", 10, "sha256:ab", BackupType.Nightly, createdAt, 30);
}
