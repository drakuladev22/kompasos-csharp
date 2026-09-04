using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Tests;

// Batch D — Wave 8 integration nümunəsi: Store Manager başqa mağazanın attendance-ini
// təsdiq edə bilməz. Bu 21 UC-nin PATTERN nümunəsidir — digərləri Batch D mini-wave-lərində
// sıralanacaq.
#pragma warning disable CS0618

public class AttendanceApprovalStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-000000000001");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-000000000002");
    private static readonly Guid Operator = new("bbbbbbbb-0000-0000-0000-000000000010");
    private static readonly Guid AttendanceId = new("cccccccc-0000-0000-0000-000000000100");

    [Fact]
    public async Task StoreManager_öz_mağazasının_təsdiqi_uğurla_keçir()
    {
        var attendance = new FakeAttendanceStore();
        var audit = new CountingAuditLog();
        var uc = AttendanceApprovalTestFactory.Build(attendance, audit);
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ok = await uc.ApproveAsync(scope, ManagerStore, AttendanceId, Operator);

        Assert.True(ok);
        Assert.Equal(1, attendance.VerifyCalls);
        Assert.Contains("checkin.step_c.approved", audit.Actions);
    }

    [Fact]
    public async Task StoreManager_başqa_mağazanın_təsdiqi_StoreScopeViolationException_atır()
    {
        var attendance = new FakeAttendanceStore();
        var audit = new CountingAuditLog();
        var uc = AttendanceApprovalTestFactory.Build(attendance, audit);
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ApproveAsync(scope, OtherStore, AttendanceId, Operator));

        Assert.Equal(OtherStore, ex.AttemptedStoreId);
        Assert.Equal("attendance.approve", ex.Operation);
        Assert.True(ex.IsSecurityCritical);

        // Fail-closed: repo çağırılmayıb, audit "approved" yazmayıb
        Assert.Equal(0, attendance.VerifyCalls);
        Assert.DoesNotContain("checkin.step_c.approved", audit.Actions);
    }

    [Fact]
    public async Task HrAdmin_AllStores_hər_hansı_mağazanı_təsdiq_edir()
    {
        var attendance = new FakeAttendanceStore();
        var audit = new CountingAuditLog();
        var uc = AttendanceApprovalTestFactory.Build(attendance, audit);
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        // HR_Admin öz tenant-ında hər mağazanı təsdiq edə bilər
        Assert.True(await uc.ApproveAsync(scope, ManagerStore, AttendanceId, Operator));
        Assert.True(await uc.ApproveAsync(scope, OtherStore, AttendanceId, Operator));
    }

    [Fact]
    public async Task Reject_də_scope_yoxlanılır()
    {
        var attendance = new FakeAttendanceStore();
        var audit = new CountingAuditLog();
        var uc = AttendanceApprovalTestFactory.Build(attendance, audit);
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), ManagerStore);

        await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.RejectAsync(scope, OtherStore, AttendanceId, Operator, "Səbəb: geç gəldi ekşin"));

        Assert.Equal(0, attendance.RejectCalls);
    }

    private sealed class FakeAttendanceStore : IAttendanceStore
    {
        public int VerifyCalls { get; private set; }
        public int RejectCalls { get; private set; }

        public Task<Guid> CreatePendingAsync(Guid employeeId, DateTimeOffset serverTime, CancellationToken cancellationToken = default)
            => Task.FromResult(Guid.NewGuid());

        // Bu sinif YALNIZ mağaza sərhədini yoxlayır — gecikmə qəsdən `false`-dur ki,
        // cərimə addımı işə düşməsin (o, `AttendanceApprovalLateArrivalFineTests`-dədir).
        public Task<AttendanceVerifyResult> VerifyAsync(Guid attendanceId, Guid verifiedByOperatorId, CancellationToken cancellationToken = default)
        {
            VerifyCalls++;
            return Task.FromResult(new AttendanceVerifyResult(true, Tenant, Guid.NewGuid(), ManagerStore, false, 0));
        }

        public Task<bool> RejectAsync(Guid attendanceId, Guid rejectedByOperatorId, string reason, CancellationToken cancellationToken = default)
        {
            RejectCalls++;
            return Task.FromResult(true);
        }

        public Task<bool> RevertVerificationAsync(Guid attendanceId, Guid verifiedByOperatorId, CancellationToken cancellationToken = default)
            => Task.FromResult(true);
    }

    private sealed class CountingAuditLog : IAuditLog
    {
        public List<string> Actions { get; } = new();

        public Task WriteAsync(string action, Guid? subjectId, CancellationToken cancellationToken = default)
        {
            Actions.Add(action);
            return Task.CompletedTask;
        }
    }
}

#pragma warning restore CS0618
