using System;
using System.Linq;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / Y-27 — <see cref="SupabaseAttendanceRepository"/>-nin SQL forması və aqreqat bərpası.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>IAttendanceRepository</c>-nin implementasiyası ÜMUMİYYƏTLƏ yox idi.
/// Gecikmə qiymətləndirməsi, icazəsiz qayıb təyini və eskalasiya — hamısı yazılmış, hamısı
/// ölü. Bu testlər yeni portun canlı sxemlə uyğunluğunu və vəziyyət keçidlərinin
/// itməməsini kilidləyir.
/// </para>
/// </summary>
public class AttendanceRepositorySqlShapeTests
{
    /// <summary>schema-snapshot: kompasos.attendance_records (21 sütun).</summary>
    private static readonly string[] LiveColumns =
    {
        "id", "tenant_id", "employee_id", "store_id", "work_date", "check_in_status",
        "requested_at", "verified_at", "verified_by", "reject_reason", "rejected_at",
        "is_late", "late_minutes", "is_unauthorized_absence", "ntp_verified",
        "escalated_at", "escalation_resolved_by", "created_at", "updated_at",
        "sync_status", "time_trust_level",
    };

    [Fact]
    public void Insert_uses_only_columns_that_exist_in_the_live_schema()
    {
        var sql = SupabaseAttendanceRepository.UpsertSql;
        var open = sql.IndexOf('(', sql.IndexOf("attendance_records", StringComparison.Ordinal));
        var close = sql.IndexOf(')', open);
        var columns = sql[(open + 1)..close]
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.NotEmpty(columns);
        foreach (var column in columns)
            Assert.Contains(column, LiveColumns);
    }

    /// <summary>
    /// <c>created_at</c>/<c>updated_at</c> INSERT siyahısında OLMAMALIDIR — TIME-1: sətrin
    /// vaxt-möhürü müştəri saatından deyil, serverdən (trigger/`now()`) gəlir.
    /// <c>sync_status</c> da yazılmır: onu buradan təyin etmək offline drenajın qərarını
    /// üstələyərdi.
    /// </summary>
    [Fact]
    public void Client_never_writes_server_owned_columns()
    {
        var sql = SupabaseAttendanceRepository.UpsertSql;
        var open = sql.IndexOf('(', sql.IndexOf("attendance_records", StringComparison.Ordinal));
        var close = sql.IndexOf(')', open);
        var insertList = sql[(open + 1)..close];

        Assert.DoesNotContain("created_at", insertList, StringComparison.Ordinal);
        Assert.DoesNotContain("sync_status", insertList, StringComparison.Ordinal);
        Assert.DoesNotContain("time_trust_level", insertList, StringComparison.Ordinal);
    }

    /// <summary>
    /// Upsert açarı cədvəldəki UNIQUE ilə EYNİ olmalıdır. <c>id</c> üzrə yazsaydıq, eyni
    /// işçi/gün üçün ikinci cəhd (kiosk ikiqat klik — adi hal) <c>23505</c> ilə çökərdi.
    /// </summary>
    [Fact]
    public void Upsert_conflict_target_matches_the_unique_constraint()
    {
        Assert.Contains("ON CONFLICT (employee_id, work_date)",
            SupabaseAttendanceRepository.UpsertSql, StringComparison.Ordinal);
    }

    /// <summary>Hər oxu tenant filtri daşımalıdır (RLS ikinci qat).</summary>
    [Fact]
    public void Every_read_filters_by_tenant()
    {
        Assert.Contains("tenant_id = @tenantId", SupabaseAttendanceRepository.SelectForDaySql, StringComparison.Ordinal);
        Assert.Contains("tenant_id = @tenantId", SupabaseAttendanceRepository.SelectPendingSql, StringComparison.Ordinal);
        Assert.Contains("tenant_id = @tenantId", SupabaseAttendanceRepository.SelectExpectedOnSql, StringComparison.Ordinal);
    }

    /// <summary>SEC-003 — təsdiq/rədd yolu sətir kilidi ilə oxunmalıdır.</summary>
    [Fact]
    public void Update_path_locks_the_row()
    {
        Assert.EndsWith("FOR UPDATE", SupabaseAttendanceRepository.SelectForDayForUpdateSql.TrimEnd(), StringComparison.Ordinal);
    }

    /// <summary>Oxu sütunlarının SIRASI reader ordinal-larına bağlıdır — sayı kilidlənir.</summary>
    [Fact]
    public void Select_projects_the_sixteen_columns_the_reader_expects()
    {
        var select = SupabaseAttendanceRepository.SelectColumns;
        var body = select[(select.IndexOf("SELECT", StringComparison.Ordinal) + 6)..
                          select.IndexOf("FROM", StringComparison.Ordinal)];

        Assert.Equal(16, body.Split(',', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Theory]
    [InlineData(AttendanceStatus.NotStarted, "NOT_STARTED")]
    [InlineData(AttendanceStatus.PendingVerification, "PENDING_VERIFICATION")]
    [InlineData(AttendanceStatus.Verified, "VERIFIED")]
    [InlineData(AttendanceStatus.Rejected, "REJECTED")]
    public void Status_round_trips_through_the_db_labels(AttendanceStatus status, string dbLabel)
    {
        Assert.Equal(dbLabel, SupabaseAttendanceRepository.StatusToDb(status));
        Assert.Equal(status, SupabaseAttendanceRepository.StatusFromDb(dbLabel));
    }

    /// <summary>Naməlum etiket SÜKUTLA bir statusa düşməməlidir.</summary>
    [Fact]
    public void Unknown_status_label_is_rejected_loudly()
    {
        Assert.Throws<NotSupportedException>(() => SupabaseAttendanceRepository.StatusFromDb("DONE"));
    }

    // ─────────────── aqreqat bərpası ─────────────── //

    /// <summary>
    /// Bərpa vəziyyət keçidlərinin invariantlarını TƏTBİQ ETMİR — artıq baş vermiş
    /// nəticəni oxuyur. Əks halda bazadakı düzgün «VERIFIED» sətri yüklənə bilməzdi.
    /// </summary>
    [Fact]
    public void Reconstitute_restores_a_verified_record_without_replaying_transitions()
    {
        var requested = new DateTimeOffset(2026, 3, 1, 8, 55, 0, TimeSpan.Zero);
        var verified = requested.AddMinutes(4);

        var record = AttendanceRecord.Reconstitute(
            id: Guid.NewGuid(), tenantId: Guid.NewGuid(), employeeId: Guid.NewGuid(),
            storeId: Guid.NewGuid(), workDate: new DateOnly(2026, 3, 1),
            status: AttendanceStatus.Verified,
            requestedAt: requested, verifiedAt: verified, verifiedBy: Guid.NewGuid(),
            rejection: null, isLate: true, lateMinutes: 7, toleranceMinutes: 5,
            isUnauthorizedAbsence: false, ntpVerified: true, escalatedAt: null);

        Assert.Equal(AttendanceStatus.Verified, record.Status);
        Assert.Equal(requested, record.RequestedAt);
        Assert.Equal(verified, record.VerifiedAt);
        Assert.True(record.Lateness!.Value.IsLate);
        Assert.Equal(7, record.Lateness!.Value.LateMinutes);
    }

    /// <summary>Bərpa domen hadisəsi YAYMIR — hər oxu bildiriş/cərimə axını tətikləməməlidir.</summary>
    [Fact]
    public void Reconstitute_does_not_raise_domain_events()
    {
        var record = AttendanceRecord.Reconstitute(
            id: Guid.NewGuid(), tenantId: Guid.NewGuid(), employeeId: Guid.NewGuid(),
            storeId: Guid.NewGuid(), workDate: new DateOnly(2026, 3, 1),
            status: AttendanceStatus.PendingVerification,
            requestedAt: DateTimeOffset.UnixEpoch, verifiedAt: null, verifiedBy: null,
            rejection: null, isLate: false, lateMinutes: 0, toleranceMinutes: 5,
            isUnauthorizedAbsence: false, ntpVerified: false, escalatedAt: null);

        Assert.Empty(record.CollectEvents());
    }

    /// <summary>
    /// Qiymətləndirilməmiş gecikmə <c>null</c> qalır — uydurma «gecikmə yoxdur» dəyəri
    /// tabelə yanlış qeyd salardı.
    /// </summary>
    [Fact]
    public void Unassessed_lateness_stays_null()
    {
        var record = AttendanceRecord.Reconstitute(
            id: Guid.NewGuid(), tenantId: Guid.NewGuid(), employeeId: Guid.NewGuid(),
            storeId: Guid.NewGuid(), workDate: new DateOnly(2026, 3, 1),
            status: AttendanceStatus.NotStarted,
            requestedAt: null, verifiedAt: null, verifiedBy: null, rejection: null,
            isLate: false, lateMinutes: 0, toleranceMinutes: 5,
            isUnauthorizedAbsence: false, ntpVerified: false, escalatedAt: null);

        Assert.Null(record.Lateness);
    }

    /// <summary>
    /// Bərpa edilmiş sətir üzərində domen məntiqi İŞLƏYİR — məhz bu, Y-27-nin mənasıdır:
    /// «icazəsiz qayıb» təyini artıq yaddaşda deyil, BAZADAN gələn sətirdə baş verir.
    /// </summary>
    [Fact]
    public void Restored_record_still_supports_unauthorized_absence_marking()
    {
        var record = AttendanceRecord.Reconstitute(
            id: Guid.NewGuid(), tenantId: Guid.NewGuid(), employeeId: Guid.NewGuid(),
            storeId: Guid.NewGuid(), workDate: new DateOnly(2026, 3, 1),
            status: AttendanceStatus.NotStarted,
            requestedAt: null, verifiedAt: null, verifiedBy: null, rejection: null,
            isLate: false, lateMinutes: 0, toleranceMinutes: 5,
            isUnauthorizedAbsence: false, ntpVerified: false, escalatedAt: null);

        var marked = record.MarkUnauthorizedAbsence(isOffDay: false, now: DateTimeOffset.UnixEpoch);

        Assert.True(marked);
        Assert.True(record.IsUnauthorizedAbsence);
        Assert.Single(record.CollectEvents());
    }

    /// <summary>Təsdiqlənmiş sətir «icazəsiz qayıb» sayılmamalıdır.</summary>
    [Fact]
    public void Verified_record_is_never_marked_as_unauthorized_absence()
    {
        var record = AttendanceRecord.Reconstitute(
            id: Guid.NewGuid(), tenantId: Guid.NewGuid(), employeeId: Guid.NewGuid(),
            storeId: Guid.NewGuid(), workDate: new DateOnly(2026, 3, 1),
            status: AttendanceStatus.Verified,
            requestedAt: DateTimeOffset.UnixEpoch, verifiedAt: DateTimeOffset.UnixEpoch,
            verifiedBy: Guid.NewGuid(), rejection: null,
            isLate: false, lateMinutes: 0, toleranceMinutes: 5,
            isUnauthorizedAbsence: false, ntpVerified: true, escalatedAt: null);

        Assert.False(record.MarkUnauthorizedAbsence(isOffDay: false, now: DateTimeOffset.UnixEpoch));
        Assert.False(record.IsUnauthorizedAbsence);
    }
}
