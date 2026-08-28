using System;
using System.Linq;
using KompasOS.Core.Domain.Attendance;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC bölmə 4 — <see cref="AttendanceRecord"/> Morning Check-in vəziyyət maşınının invariantları.
/// <para>
/// Bu testlər aqreqatı <c>MorningCheckInUseCase</c>-in yeni portlar üstündə
/// yenidən yazılışından ƏVVƏL harness kimi çıxış edir. Vəziyyət keçidləri,
/// 45-dəqiqəlik timeout eskalasiyası və İcazəsiz Qayıb qaydası burada dondurulur.
/// </para>
/// </summary>
public class AttendanceRecordTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Op = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateOnly WorkDate = new(2026, 3, 1);
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────────────── UTC INVARIANT ─────────────────────────── //

    [Fact]
    public void RequestCheckIn_Requires_Utc_Timestamp()
    {
        // TIME-1: bütün DateTimeOffset UTC olmalıdır (CLAUDE.md §4).
        var record = New();
        var localOffset = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.FromHours(4));
        Assert.Throws<ArgumentException>(() => record.RequestCheckIn(localOffset, ntpVerified: true));
    }

    [Fact]
    public void Verify_Requires_Utc_Timestamps()
    {
        var record = Pending();
        var localOffset = new DateTimeOffset(2026, 3, 1, 9, 5, 0, TimeSpan.FromHours(4));
        Assert.Throws<ArgumentException>(() =>
            record.Verify(Op, localOffset, scheduledStart: null, lateToleranceMinutes: 15));
    }

    // ─────────────────────────── STEP A: REQUEST CHECK-IN ─────────────────────────── //

    [Fact]
    public void RequestCheckIn_From_NotStarted_Moves_To_PendingVerification()
    {
        var record = New();
        record.RequestCheckIn(T0, ntpVerified: true);

        Assert.Equal(AttendanceStatus.PendingVerification, record.Status);
        Assert.Equal(T0, record.RequestedAt);
        Assert.True(record.NtpVerified);
        Assert.True(record.IsAwaitingOperator);
        Assert.False(record.CanRequestLeave);   // yalnız Verified-də icazə istəmək olar
    }

    [Fact]
    public void RequestCheckIn_Records_MorningCheckInRequestedEvent()
    {
        var record = New();
        record.RequestCheckIn(T0, ntpVerified: false);
        var evt = Assert.IsType<MorningCheckInRequestedEvent>(Assert.Single(record.CollectEvents()));
        Assert.Equal(Emp, evt.EmployeeId);
        Assert.False(evt.NtpVerified);
    }

    [Fact]
    public void RequestCheckIn_Blocked_When_Already_Verified()
    {
        var record = Verified();
        Assert.Throws<InvalidOperationException>(() => record.RequestCheckIn(T0.AddMinutes(1), true));
    }

    [Fact]
    public void RequestCheckIn_Blocked_When_Already_PendingVerification()
    {
        var record = Pending();
        Assert.Throws<InvalidOperationException>(() => record.RequestCheckIn(T0.AddMinutes(1), true));
    }

    [Fact]
    public void RequestCheckIn_After_Rejection_Restarts_Cleanly()
    {
        // Bölmə 4: rəddən sonra status ⚪-ya qayıdır → işçi yenidən [İşə Başladım] basa bilər.
        var record = Pending();
        record.Reject(Op, "səbəb ən azı on simvol", T0.AddMinutes(1));
        record.CollectEvents();

        record.RequestCheckIn(T0.AddMinutes(2), ntpVerified: true);
        Assert.Equal(AttendanceStatus.PendingVerification, record.Status);
        Assert.False(record.IsUnauthorizedAbsence);
    }

    // ─────────────────────────── STEP C: VERIFY ─────────────────────────── //

    [Fact]
    public void Verify_Only_From_PendingVerification()
    {
        var fresh = New();
        Assert.Throws<InvalidOperationException>(() =>
            fresh.Verify(Op, T0, scheduledStart: null, lateToleranceMinutes: 15));

        var already = Verified();
        Assert.Throws<InvalidOperationException>(() =>
            already.Verify(Op, T0.AddMinutes(1), scheduledStart: null, lateToleranceMinutes: 15));
    }

    [Fact]
    public void Verify_Without_ScheduledStart_Yields_Empty_Lateness()
    {
        var record = Pending();
        var assessment = record.Verify(Op, T0.AddMinutes(20), scheduledStart: null, lateToleranceMinutes: 15);

        Assert.False(assessment.IsLate);
        Assert.Equal(0, assessment.LateMinutes);
        Assert.Null(assessment.ScheduledStart);
        Assert.Equal(AttendanceStatus.Verified, record.Status);
        Assert.Equal(Op, record.VerifiedBy);
    }

    [Fact]
    public void Verify_Within_Tolerance_Is_Not_Late()
    {
        // 09:00 planlı, 09:14 təsdiq, 15-dəq tolerantlıq → gecikmə YOX.
        var record = Pending();
        var start = T0;
        var assessment = record.Verify(Op, T0.AddMinutes(14), scheduledStart: start, lateToleranceMinutes: 15);
        Assert.False(assessment.IsLate);
        Assert.Equal(0, assessment.LateMinutes);
    }

    [Fact]
    public void Verify_Beyond_Tolerance_Marks_Late_But_Does_Not_Create_Fine()
    {
        // 09:00 planlı, 09:30 təsdiq, 15-dəq tolerantlıq → 15 dəq gecikmə.
        var record = Pending();
        var assessment = record.Verify(Op, T0.AddMinutes(30), scheduledStart: T0, lateToleranceMinutes: 15);
        Assert.True(assessment.IsLate);
        Assert.Equal(15, assessment.LateMinutes);
        // Bölmə 4: gecikmə cərimə YARATMIR — tabel məlumatıdır.
        Assert.False(assessment.CreatesFine);
    }

    [Fact]
    public void Verify_Rejects_Negative_Tolerance()
    {
        var record = Pending();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            record.Verify(Op, T0.AddMinutes(5), scheduledStart: T0, lateToleranceMinutes: -1));
    }

    [Fact]
    public void Verify_Records_MorningCheckInVerifiedEvent_With_Lateness_Flag()
    {
        var record = Pending();
        record.CollectEvents();  // yaradılış hadisəsini boşalt

        record.Verify(Op, T0.AddMinutes(30), scheduledStart: T0, lateToleranceMinutes: 10);
        var evt = Assert.IsType<MorningCheckInVerifiedEvent>(Assert.Single(record.CollectEvents()));
        Assert.Equal(Op, evt.OperatorId);
        Assert.True(evt.IsLate);
    }

    // ─────────────────────────── STEP C: REJECT ─────────────────────────── //

    [Fact]
    public void Reject_Only_From_PendingVerification()
    {
        var fresh = New();
        Assert.Throws<InvalidOperationException>(() =>
            fresh.Reject(Op, "səbəb ən azı on simvol", T0));
    }

    [Fact]
    public void Reject_Requires_Reason_Of_At_Least_10_Chars()
    {
        var record = Pending();
        // "Root parametri deyil" — 10 simvol minimum insana-uyğun standarttır.
        Assert.Throws<InvalidOperationException>(() => record.Reject(Op, "qısa", T0.AddMinutes(1)));
        Assert.Throws<InvalidOperationException>(() => record.Reject(Op, "         ", T0.AddMinutes(1)));
    }

    [Fact]
    public void Reject_Returns_Status_To_NotStarted_And_Clears_RequestedAt()
    {
        var record = Pending();
        record.Reject(Op, "səbəb ən azı on simvol", T0.AddMinutes(1));

        // Bölmə 4: «status ⚪ Günə Başlamayıb-a QAYIDIR».
        Assert.Equal(AttendanceStatus.NotStarted, record.Status);
        Assert.Null(record.RequestedAt);
        Assert.Null(record.EscalatedAt);
        Assert.Equal(1, record.RejectionCount);
        Assert.NotNull(record.Rejection);
        Assert.Equal("səbəb ən azı on simvol", record.Rejection!.Reason);
    }

    [Fact]
    public void Reject_Trims_Reason_Before_LengthCheck()
    {
        var record = Pending();
        // Kənar boşluqları kəs, sonra uzunluğu ölç: 10 simvol tam.
        record.Reject(Op, "  abcdefghij  ", T0.AddMinutes(1));
        Assert.Equal("abcdefghij", record.Rejection!.Reason);
    }

    [Fact]
    public void Reject_Increments_RejectionCount_On_Each_Cycle()
    {
        // Bölmə 4: təkrarlanan rədd araşdırma siqnalıdır.
        var record = Pending();
        record.Reject(Op, "birinci səbəb uzun", T0.AddMinutes(1));
        record.RequestCheckIn(T0.AddMinutes(2), true);
        record.Reject(Op, "ikinci səbəb uzundur", T0.AddMinutes(3));
        Assert.Equal(2, record.RejectionCount);
    }

    // ─────────────────────────── 45-DƏQİQƏLİK TIMEOUT ESKALASİYA ─────────────────────────── //

    [Fact]
    public void EscalateTimeout_Only_When_Pending()
    {
        var fresh = New();
        Assert.False(fresh.EscalateTimeout(T0.AddHours(1), 45));

        var verified = Verified();
        Assert.False(verified.EscalateTimeout(T0.AddHours(1), 45));
    }

    [Fact]
    public void EscalateTimeout_Requires_Full_Wait_Window()
    {
        var record = Pending();
        // 44 dəq gözlədi → hələ eskalasiya olmur.
        Assert.False(record.EscalateTimeout(T0.AddMinutes(44), 45));
        Assert.Null(record.EscalatedAt);
    }

    [Fact]
    public void EscalateTimeout_Triggers_At_Or_After_Threshold_And_Keeps_Pending_Status()
    {
        var record = Pending();
        var now = T0.AddMinutes(45);

        Assert.True(record.EscalateTimeout(now, 45));
        Assert.Equal(now, record.EscalatedAt);
        // Bölmə 4: sətir 🟡 QALIR ki, HR_Admin/CEO manual həll edə bilsin.
        Assert.Equal(AttendanceStatus.PendingVerification, record.Status);
    }

    [Fact]
    public void EscalateTimeout_Records_Event_Once()
    {
        var record = Pending();
        record.CollectEvents();  // yaradılış hadisəsini boşalt

        record.EscalateTimeout(T0.AddMinutes(60), 45);
        var evt = Assert.IsType<VerificationTimeoutEscalatedEvent>(Assert.Single(record.CollectEvents()));
        Assert.Equal(60, evt.WaitingMinutes);

        // İkinci çağırış artıq eskalasiya etmir → yeni event yayılmır.
        Assert.False(record.EscalateTimeout(T0.AddMinutes(120), 45));
        Assert.Empty(record.CollectEvents());
    }

    // ─────────────────────────── İCAZƏSİZ QAYIB ─────────────────────────── //

    [Fact]
    public void MarkUnauthorizedAbsence_Ignored_On_OffDay()
    {
        var record = New();
        Assert.False(record.MarkUnauthorizedAbsence(isOffDay: true, now: T0.AddHours(23)));
        Assert.False(record.IsUnauthorizedAbsence);
    }

    [Fact]
    public void MarkUnauthorizedAbsence_Ignored_When_Already_Verified()
    {
        var record = Verified();
        Assert.False(record.MarkUnauthorizedAbsence(isOffDay: false, now: T0.AddHours(23)));
        Assert.False(record.IsUnauthorizedAbsence);
    }

    [Fact]
    public void MarkUnauthorizedAbsence_Sets_Flag_Once()
    {
        var record = New();
        Assert.True(record.MarkUnauthorizedAbsence(isOffDay: false, now: T0.AddHours(23)));
        Assert.True(record.IsUnauthorizedAbsence);

        // İkinci çağırış idempotentdir — event təkrar yayılmır.
        Assert.False(record.MarkUnauthorizedAbsence(isOffDay: false, now: T0.AddHours(24)));
        var events = record.CollectEvents();
        Assert.Single(events, e => e is UnauthorizedAbsenceDetectedEvent);
    }

    // ─────────────────────────── köməkçi (fabriklər) ─────────────────────────── //

    private static AttendanceRecord New() =>
        new(Guid.NewGuid(), Tenant, Emp, Store, WorkDate);

    private static AttendanceRecord Pending()
    {
        var r = New();
        r.RequestCheckIn(T0, ntpVerified: true);
        return r;
    }

    private static AttendanceRecord Verified()
    {
        var r = Pending();
        r.Verify(Op, T0.AddMinutes(5), scheduledStart: null, lateToleranceMinutes: 15);
        return r;
    }
}
