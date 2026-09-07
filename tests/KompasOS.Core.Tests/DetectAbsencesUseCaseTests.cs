using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// TAPINTI #19 — <b><c>is_unauthorized_absence</c> heç vaxt yazılmırdı.</b>
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>AttendanceRecord.MarkUnauthorizedAbsence</c> tam yazılmışdı,
/// lakin produksiyada onu HEÇ KİM çağırmırdı. Sütunu OXUYANLAR isə var idi — aylıq
/// hesabatın «icazəsiz qayıb» sütunu və işçi-itkisi riskinin davamiyyət siqnalı.
/// Nəticə: ay ərzində 10 planlı günə gəlməyən işçi HR-ə «0 icazəsiz qayıb» kimi görünürdü
/// və <c>ATTRITION_ATTENDANCE_VIOLATION_WEIGHT</c> heç vaxt tətbiq olunmurdu.
/// </para>
/// </summary>
public class DetectAbsencesUseCaseTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-0000000000a1");
    private static readonly Guid Emp = new("bbbbbbbb-0000-0000-0000-0000000000a2");
    private static readonly Guid Store = new("cccccccc-0000-0000-0000-0000000000a3");
    private static readonly DateOnly Day = new(2026, 3, 10);
    private static readonly DateTimeOffset Now = new(2026, 3, 11, 9, 0, 0, TimeSpan.Zero);

    private static TenantScope Scope => TenantScope.Create(Tenant);

    /// <summary>Sətri OLMAYAN işçi (pure no-show) də işarələnir — ən ağır hal.</summary>
    [Fact]
    public async Task An_employee_with_no_attendance_row_is_marked_absent()
    {
        var store = new StubStore(Candidate(recordId: null, AttendanceStatus.NotStarted));
        var events = new CapturingEvents();
        var audit = new RecordingAudit();

        var marked = await new DetectAbsencesUseCase(store, new FixedClock(Now), events, audit)
            .RunAsync(Scope, Tenant);

        Assert.Equal(1, marked);
        Assert.Single(store.Marked);
        Assert.Contains(events.All, e => e is UnauthorizedAbsenceDetectedEvent);
        Assert.Contains(audit.Actions, a => a.StartsWith("attendance.absence_detected", StringComparison.Ordinal));
    }

    /// <summary>Gəlişi qeydə alınmış, lakin təsdiqlənməmiş sətir də qayıbdır.</summary>
    [Fact]
    public async Task A_pending_row_is_also_marked_absent()
    {
        var store = new StubStore(Candidate(Guid.NewGuid(), AttendanceStatus.PendingVerification));

        var marked = await new DetectAbsencesUseCase(
            store, new FixedClock(Now), new CapturingEvents(), new RecordingAudit())
            .RunAsync(Scope, Tenant);

        Assert.Equal(1, marked);
    }

    /// <summary>
    /// Yazını BAŞQA tur qabaqlasa (şərti SQL 0 sətir toxunur) hadisə YAYILMIR — əks halda
    /// eyni qayıb üçün iki bildiriş gedərdi.
    /// </summary>
    [Fact]
    public async Task A_lost_race_neither_counts_nor_dispatches()
    {
        var store = new StubStore(Candidate(null, AttendanceStatus.NotStarted)) { MarkSucceeds = false };
        var events = new CapturingEvents();

        var marked = await new DetectAbsencesUseCase(
            store, new FixedClock(Now), events, new RecordingAudit())
            .RunAsync(Scope, Tenant);

        Assert.Equal(0, marked);
        Assert.Empty(events.All);
    }

    /// <summary>
    /// Doğrulanmamış saatla qayıb YAZILMIR — fail-closed. Səhv gün sərhədi işçiyə HAQSIZ
    /// qayıb yazardı və bu, birbaşa aylıq hesabata düşür.
    /// </summary>
    [Fact]
    public async Task An_untrusted_clock_skips_the_run()
    {
        var store = new StubStore(Candidate(null, AttendanceStatus.NotStarted));
        var audit = new RecordingAudit();

        var marked = await new DetectAbsencesUseCase(
            store, new FixedClock(Now, TimeTrustLevel.Untrusted), new CapturingEvents(), audit)
            .RunAsync(Scope, Tenant);

        Assert.Equal(0, marked);
        Assert.Empty(store.Marked);
        Assert.Contains("attendance.absence_scan.untrusted_clock", audit.Actions);
    }

    // ─────────────── qoşqular ───────────────

    private static AbsenceCandidate Candidate(Guid? recordId, AttendanceStatus status) =>
        new(Emp, Store, Day, recordId, status);

    private sealed class StubStore : IAbsenceDetectionStore
    {
        private readonly IReadOnlyList<AbsenceCandidate> _candidates;
        public List<AbsenceCandidate> Marked { get; } = new();

        /// <summary>Şərti SQL-in «başqası qabaqladı» qolunu modelləşdirir.</summary>
        public bool MarkSucceeds { get; set; } = true;

        public StubStore(params AbsenceCandidate[] candidates) => _candidates = candidates;

        public Task<IReadOnlyList<AbsenceCandidate>> ListCandidatesAsync(
            TenantScope scope, DateTimeOffset now, int lookbackDays, CancellationToken ct = default)
            => Task.FromResult(_candidates);

        public Task<bool> MarkAbsenceAsync(
            TenantScope scope, AbsenceCandidate candidate, DateTimeOffset detectedAt,
            CancellationToken ct = default)
        {
            if (!MarkSucceeds) return Task.FromResult(false);
            Marked.Add(candidate);
            return Task.FromResult(true);
        }
    }

    private sealed class FixedClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        private readonly TimeTrustLevel _trust;
        public FixedClock(DateTimeOffset now, TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
        { _now = now; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((_now, _trust));
    }

    private sealed class CapturingEvents : IDomainEventDispatcher
    {
        public List<IDomainEvent> All { get; } = new();
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
        { All.AddRange(events); return Task.CompletedTask; }
    }

    private sealed class RecordingAudit : IAuditLog
    {
        public List<string> Actions { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        { Actions.Add(action); return Task.CompletedTask; }
    }
}
