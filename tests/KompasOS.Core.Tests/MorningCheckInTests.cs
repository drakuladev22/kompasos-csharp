#pragma warning disable CS0618
using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 3 — Morning Check-in STEP A/B (STEP C ayrı use-case).</summary>
public class MorningCheckInTests
{
    private static readonly Guid Emp = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid Store = new("cccccccc-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    // Y-04 (qalıq): Root scope-lu `StartAsync(Guid, string, ct)` overload-u SİLİNDİ —
    // testlər də real tenant/store scope-u ilə işləyir. (CS0618 fayl başında söndürülüb.)
    private static readonly StoreScope Scope = StoreScope.SingleStore(
        TenantScope.ForTests(new Guid("dddddddd-bbbb-bbbb-bbbb-bbbbbbbbbbbb")), Store);

    [Fact]
    public async Task UntrustedClock_BlocksAll()
    {
        var uc = new MorningCheckInUseCase(
            new FakeClock(TimeTrustLevel.Untrusted),
            new AlwaysGoodHasher(),
            new WithCreds(Emp),
            new AlwaysAllowedFace(),
            new NoopAttendance(),
            new NoopAudit());
        var r = await uc.StartAsync(Scope, Emp, Store, "1234");
        Assert.Equal(CheckInOutcome.UntrustedClock, r.Outcome);
    }

    [Fact]
    public async Task InvalidPin_Rejected_BeforeFace()
    {
        var uc = new MorningCheckInUseCase(
            new FakeClock(TimeTrustLevel.ServerVerified),
            new BadHasher(),
            new WithCreds(Emp),
            new AlwaysAllowedFace(),
            new NoopAttendance(),
            new NoopAudit());
        var r = await uc.StartAsync(Scope, Emp, Store, "0000");
        Assert.Equal(CheckInOutcome.InvalidPin, r.Outcome);
    }

    [Fact]
    public async Task FaceBlocked_Rejected_AfterPin()
    {
        var uc = new MorningCheckInUseCase(
            new FakeClock(TimeTrustLevel.ServerVerified),
            new AlwaysGoodHasher(),
            new WithCreds(Emp),
            new BlockedFace(),
            new NoopAttendance(),
            new NoopAudit());
        var r = await uc.StartAsync(Scope, Emp, Store, "1234");
        Assert.Equal(CheckInOutcome.FaceRejected, r.Outcome);
    }

    [Fact]
    public async Task Success_ReturnsPendingWithAttendanceId()
    {
        var att = new NoopAttendance();
        var uc = new MorningCheckInUseCase(
            new FakeClock(TimeTrustLevel.ServerVerified),
            new AlwaysGoodHasher(),
            new WithCreds(Emp),
            new AlwaysAllowedFace(),
            att,
            new NoopAudit());
        var r = await uc.StartAsync(Scope, Emp, Store, "1234");
        Assert.Equal(CheckInOutcome.PendingOperatorApproval, r.Outcome);
        Assert.NotNull(r.AttendanceId);
    }

    private sealed class FakeClock : IServerClock
    {
        private readonly TimeTrustLevel _trust;
        public FakeClock(TimeTrustLevel t) => _trust = t;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((DateTimeOffset.UtcNow, _trust));
    }
    private sealed class AlwaysGoodHasher : IPinHasher { public string Hash(string p) => "h"; public bool Verify(string p, string h) => true; public bool IsUsingCurrentPepper(string h) => true; }
    private sealed class BadHasher : IPinHasher { public string Hash(string p) => "h"; public bool Verify(string p, string h) => false; public bool IsUsingCurrentPepper(string h) => true; }
    private sealed class WithCreds : IEmployeeCredentialsStore
    {
        private readonly Guid _id;
        public WithCreds(Guid id) => _id = id;
        public Task<EmployeeCredentials?> GetAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult<EmployeeCredentials?>(new EmployeeCredentials(_id, "h", null, 0, null, false));
        public Task UpdateAttemptsAsync(Guid id, int f, DateTimeOffset? l, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class AlwaysAllowedFace : IFaceControlService
    {
        public bool IsAvailable => true;
        public Task<FaceGateResult> VerifyAsync(Guid u, FaceGatePoint p, CancellationToken ct = default)
            => Task.FromResult(new FaceGateResult(FaceGateOutcome.Allowed, 0.9, null));
    }
    private sealed class BlockedFace : IFaceControlService
    {
        public bool IsAvailable => true;
        public Task<FaceGateResult> VerifyAsync(Guid u, FaceGatePoint p, CancellationToken ct = default)
            => Task.FromResult(new FaceGateResult(FaceGateOutcome.Blocked, 0.1, "test"));
    }
    private sealed class NoopAttendance : IAttendanceStore
    {
        public Task<Guid> CreatePendingAsync(Guid e, DateTimeOffset s, CancellationToken ct = default) => Task.FromResult(Guid.NewGuid());
        public Task<AttendanceVerifyResult> VerifyAsync(Guid a, Guid o, CancellationToken ct = default)
            => Task.FromResult(new AttendanceVerifyResult(true, null, null, null, false, 0));
        public Task<bool> RejectAsync(Guid a, Guid o, string r, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> RevertVerificationAsync(Guid a, Guid o, CancellationToken ct = default) => Task.FromResult(true);
    }
    private sealed class NoopAudit : IAuditLog { public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask; }
}
