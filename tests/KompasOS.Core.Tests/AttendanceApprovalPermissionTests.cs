using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Tests;

/// <summary>
/// K-20 — <see cref="AttendanceApprovalUseCase"/> runtime səlahiyyət qapısı.
///
/// <para>
/// <b>NİYƏ BU TESTLƏR VAR:</b> bu sinif HEÇ BİR icazə yoxlamırdı. Sənədi
/// «<c>can_verify_returns</c> əvvəl <c>PermissionGuard</c>-da yoxlanılıb» deyirdi, halbuki
/// <c>PermissionGuard.CanGrant</c> tamamilə başqa suala cavab verir: flag KİMƏ VERİLƏ bilər.
/// Aktorun onu HAZIRDA daşıyıb-daşımadığı heç yerdə soruşulmurdu — və məhz bu yol işçiyə
/// <b>pul cəriməsi</b> yazır.
/// </para>
/// </summary>
public class AttendanceApprovalPermissionTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid StoreId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OperatorId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid AttendanceId = Guid.Parse("44444444-4444-4444-4444-444444444444");

#pragma warning disable CS0618 // test scope-u
    private static StoreScope Scope => StoreScope.ForTests(TenantScope.ForTests(TenantId), StoreId);
#pragma warning restore CS0618

    [Fact]
    public async Task Approve_Is_Refused_Without_CanVerifyReturns()
    {
        var store = new SpyAttendanceStore();
        var uc = Build(store, granted: false, out var audit);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => uc.ApproveAsync(Scope, StoreId, AttendanceId, OperatorId));

        // Ən vacib hissə: DB-yə HEÇ NƏ yazılmayıb.
        Assert.Equal(0, store.VerifyCalls);
    }

    [Fact]
    public async Task Reject_Is_Refused_Without_CanVerifyReturns()
    {
        var store = new SpyAttendanceStore();
        var uc = Build(store, granted: false, out _);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => uc.RejectAsync(Scope, StoreId, AttendanceId, OperatorId, "Kifayət qədər uzun səbəb"));

        Assert.Equal(0, store.RejectCalls);
    }

    /// <summary>İcazəsiz cəhd təhlükəsizlik hadisəsidir — sükutla yox olmamalıdır.</summary>
    [Fact]
    public async Task A_Refused_Attempt_Is_Audited()
    {
        var uc = Build(new SpyAttendanceStore(), granted: false, out var audit);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => uc.ApproveAsync(Scope, StoreId, AttendanceId, OperatorId));

        Assert.Contains("checkin.step_c.approve.denied", audit.Actions);
    }

    [Fact]
    public async Task Approve_Proceeds_When_The_Flag_Is_Held()
    {
        var store = new SpyAttendanceStore();
        var uc = Build(store, granted: true, out _);

        var ok = await uc.ApproveAsync(Scope, StoreId, AttendanceId, OperatorId);

        Assert.True(ok);
        Assert.Equal(1, store.VerifyCalls);
    }

    /// <summary>Asılılıq opsional olsaydı, DI-da unudulan gün qapı sükutla açılardı.</summary>
    [Fact]
    public void The_Permission_Service_Is_A_Required_Dependency()
    {
        var audit = new RecordingAudit();
        Assert.Throws<ArgumentNullException>(() => new AttendanceApprovalUseCase(
            new SpyAttendanceStore(), audit,
            new FineIssuanceUseCase(new NullFineRepo(), new NullDispatcher(), new FixedClock(), audit, AlwaysAllowPermissions.Instance),
            new ZeroLimits(),
            permissions: null!));
    }

    /// <summary>
    /// Rədd işçiyə ÇATIR (canlı QA, 2026-09-27): rədd port yazısından keçdiyi üçün
    /// aqreqatın hadisəsi heç vaxt yaranmırdı — işçi rəddin səbəbini heç yerdən öyrənmirdi.
    /// </summary>
    [Fact]
    public async Task A_Rejection_Raises_The_Event_That_Tells_The_Employee_Why()
    {
        var employee = Guid.NewGuid();
        var events = new RecordingDispatcher();
        var audit = new RecordingAudit();
        var uc = new AttendanceApprovalUseCase(
            new SpyAttendanceStore(), audit,
            new FineIssuanceUseCase(new NullFineRepo(), new NullDispatcher(), new FixedClock(), audit, AlwaysAllowPermissions.Instance),
            new ZeroLimits(), new TogglePermissions(true), events, new FixedClock());

        var result = await uc.RejectAsync(Scope, StoreId, AttendanceId, OperatorId,
            "  Kamerada başqa şəxs görünür  ", employeeId: employee);

        Assert.True(result.IsOk);
        var e = Assert.IsType<MorningCheckInRejectedEvent>(Assert.Single(events.Events));
        Assert.Equal(employee, e.EmployeeId);
        Assert.Equal(TenantId, e.TenantId);
        Assert.Equal("Kamerada başqa şəxs görünür", e.Reason);
    }

    /// <summary>İşçi bilinmirsə (köhnə çağırış) rədd yenə yazılır — bildiriş əlavədir.</summary>
    [Fact]
    public async Task A_Rejection_Without_The_Employee_Still_Succeeds_Silently()
    {
        var events = new RecordingDispatcher();
        var audit = new RecordingAudit();
        var store = new SpyAttendanceStore();
        var uc = new AttendanceApprovalUseCase(
            store, audit,
            new FineIssuanceUseCase(new NullFineRepo(), new NullDispatcher(), new FixedClock(), audit, AlwaysAllowPermissions.Instance),
            new ZeroLimits(), new TogglePermissions(true), events, new FixedClock());

        var result = await uc.RejectAsync(Scope, StoreId, AttendanceId, OperatorId, "Kifayət qədər uzun səbəb");

        Assert.True(result.IsOk);
        Assert.Equal(1, store.RejectCalls);
        Assert.Empty(events.Events);
    }

    // ═══════════════════════════ qoşqular ═══════════════════════════

    private sealed class RecordingDispatcher : IDomainEventDispatcher
    {
        public List<IDomainEvent> Events { get; } = new();
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
        {
            Events.AddRange(events);
            return Task.CompletedTask;
        }
    }

    private static AttendanceApprovalUseCase Build(
        SpyAttendanceStore store, bool granted, out RecordingAudit audit)
    {
        audit = new RecordingAudit();
        return new AttendanceApprovalUseCase(
            store, audit,
            new FineIssuanceUseCase(new NullFineRepo(), new NullDispatcher(), new FixedClock(), audit, AlwaysAllowPermissions.Instance),
            new ZeroLimits(),
            new TogglePermissions(granted));
    }

    private sealed class TogglePermissions : IPermissionService
    {
        private readonly bool _granted;
        public TogglePermissions(bool granted) => _granted = granted;

        public Task<bool> HasPermissionAsync(Guid userId, string key, CancellationToken ct = default) =>
            Task.FromResult(_granted);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) =>
            Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class SpyAttendanceStore : IAttendanceStore
    {
        public int VerifyCalls { get; private set; }
        public int RejectCalls { get; private set; }

        public Task<Guid> CreatePendingAsync(
            Guid employeeId, DateTimeOffset serverTime, CancellationToken ct = default)
            => Task.FromResult(AttendanceId);

        public Task<AttendanceVerifyResult> VerifyAsync(Guid id, Guid operatorId, CancellationToken ct = default)
        {
            VerifyCalls++;
            // Gecikmə yoxdur → cərimə addımı işə düşmür (dərəcə onsuz da 0-dır).
            return Task.FromResult(new AttendanceVerifyResult(
                true, IsLate: false, LateMinutes: 0,
                TenantId: TenantId, EmployeeId: Guid.NewGuid(), StoreId: StoreId));
        }

        public Task<bool> RevertVerificationAsync(Guid id, Guid operatorId, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<bool> RejectAsync(Guid id, Guid operatorId, string reason, CancellationToken ct = default)
        {
            RejectCalls++;
            return Task.FromResult(true);
        }
    }

    private sealed class RecordingAudit : IAuditLog
    {
        public List<string> Actions { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        {
            Actions.Add(action);
            return Task.CompletedTask;
        }
    }

    private sealed class NullFineRepo : IFineRepository
    {
        public Task<Fine?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());
        public Task SaveAsync(Fine fine, CancellationToken ct = default)
            => throw new InvalidOperationException("Bu testdə cərimə yazılmamalıdır.");
    }

    private sealed class NullDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class FixedClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((new DateTimeOffset(2026, 3, 17, 9, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    /// <summary>Bütün limitlər 0 — cərimə dərəcəsi sıfır olduğu üçün pul addımı işə düşmür.</summary>
    private sealed class ZeroLimits : ISystemLimits
    {
#pragma warning disable CS0618 // saxta adapter köhnə imzaları realizə edir
        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult("0");
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(0);
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(0m);
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default)
            => ValueTask.FromResult(false);
#pragma warning restore CS0618
    }
}
