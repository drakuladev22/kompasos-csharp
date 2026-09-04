using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 10 D3: Camera Operator STRUCTURAL olaraq SingleStore daşıyır — başqa
// mağazanın işçisinin check-in-ini keçirə bilməz; StoreScopeViolationException fail-closed.
// HR_Admin (AllStores) hər hansı mağazanın işçisini keçirir.
#pragma warning disable CS0618

public class MorningCheckInStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-000000000d34");
    private static readonly Guid KioskStore = new("11111111-0000-0000-0000-000000000d34");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-000000000d34");
    private static readonly Guid Emp = new("bbbbbbbb-0000-0000-0000-000000000d34");

    [Fact]
    public async Task Camera_SingleStore_öz_mağaza_işçisini_keçirir()
    {
        var att = new NoopAttendance();
        var uc = BuildUc(att);
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), KioskStore);

        var r = await uc.StartAsync(scope, Emp, KioskStore, "1234");

        Assert.Equal(CheckInOutcome.PendingOperatorApproval, r.Outcome);
        Assert.Equal(1, att.CreateCalls);
    }

    [Fact]
    public async Task Camera_SingleStore_başqa_mağaza_işçisi_atılır()
    {
        var att = new NoopAttendance();
        var uc = BuildUc(att);
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), KioskStore);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.StartAsync(scope, Emp, OtherStore, "1234"));

        Assert.Equal(OtherStore, ex.AttemptedStoreId);
        Assert.Equal("checkin.step_a", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
        // Fail-closed: attendance yaradılmadı
        Assert.Equal(0, att.CreateCalls);
    }

    [Fact]
    public async Task HrAdmin_AllStores_hər_mağaza_işçisini_keçirir()
    {
        var att = new NoopAttendance();
        var uc = BuildUc(att);
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var r1 = await uc.StartAsync(scope, Emp, KioskStore, "1234");
        var r2 = await uc.StartAsync(scope, Emp, OtherStore, "1234");

        Assert.Equal(CheckInOutcome.PendingOperatorApproval, r1.Outcome);
        Assert.Equal(CheckInOutcome.PendingOperatorApproval, r2.Outcome);
        Assert.Equal(2, att.CreateCalls);
    }

    /// <summary>
    /// Y-04 (qalıq) — köhnə <c>StartAsync(Guid, string, ct)</c> overload-u SİLİNDİ. O,
    /// <c>TenantScope.Root</c> ötürürdü: mağaza assertion-ı atlanır, credential oxu/yazısında
    /// tenant filtri sönür, audit sətri tenant-sız qalırdı.
    ///
    /// <para>
    /// <b>Bu test köhnə «legacy imza hələ işləyir» testinin YERİNƏ gəlir.</b> Sadəcə silmək
    /// kifayət etmirdi: <c>StoreScope.AllStores(TenantScope.Root)</c> eyni yolu ön qapıdan
    /// yenidən açardı. Ona görə qadağa scope-un ÖZÜNDƏ yoxlanılır.
    /// </para>
    /// <para>Sabotaj: <c>StartInternalAsync</c>-dəki <c>scope.IsRoot</c> yoxlamasını sil.</para>
    /// </summary>
    [Fact]
    public async Task Root_scope_ilə_check_in_fail_closed_rədd_edilir()
    {
        var att = new NoopAttendance();
        var uc = BuildUc(att);
        var rootScope = StoreScope.AllStores(TenantScope.Root);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => uc.StartAsync(rootScope, Emp, KioskStore, "1234"));

        // Fail-closed: heç bir attendance sətri yaradılmadı.
        Assert.Equal(0, att.CreateCalls);
    }

    private static MorningCheckInUseCase BuildUc(NoopAttendance att) =>
        new(
            new FakeClock(TimeTrustLevel.ServerVerified),
            new AlwaysGoodHasher(),
            new WithCreds(Emp),
            new AlwaysAllowedFace(),
            att,
            new NoopAudit());

    private sealed class FakeClock : IServerClock
    {
        private readonly TimeTrustLevel _trust;
        public FakeClock(TimeTrustLevel t) => _trust = t;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((DateTimeOffset.UtcNow, _trust));
    }
    private sealed class AlwaysGoodHasher : IPinHasher
    {
        public string Hash(string p) => "h";
        public bool Verify(string p, string h) => true;
        public bool IsUsingCurrentPepper(string h) => true;
    }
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
    private sealed class NoopAttendance : IAttendanceStore
    {
        public int CreateCalls { get; private set; }
        public Task<Guid> CreatePendingAsync(Guid e, DateTimeOffset s, CancellationToken ct = default)
        {
            CreateCalls++;
            return Task.FromResult(Guid.NewGuid());
        }
        public Task<AttendanceVerifyResult> VerifyAsync(Guid a, Guid o, CancellationToken ct = default)
            => Task.FromResult(new AttendanceVerifyResult(true, null, null, null, false, 0));
        public Task<bool> RejectAsync(Guid a, Guid o, string r, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> RevertVerificationAsync(Guid a, Guid o, CancellationToken ct = default) => Task.FromResult(true);
    }
    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
