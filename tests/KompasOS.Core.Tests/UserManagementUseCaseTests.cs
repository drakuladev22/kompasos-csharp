using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;
using static KompasOS.Core.Tests.HrTestSupport;

namespace KompasOS.Core.Tests;

/// <summary>SPEC bölmə 3, 5 — UserManagementUseCase invariantları:
/// Strict Hierarchy Guard, öz-hesabını-deaktivetmə qadağası, admin şifrə sıfırlaması → must_change.</summary>
public class UserManagementUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task HrAdmin_Cannot_Deactivate_Ceo()
    {
        // Strict Hierarchy: HR_Admin CEO-nun hesabına toxuna bilməz.
        var hr = WithFlag(SystemRole.HrAdmin, Permission.CanManageEmployees);
        var ceo = MakeEmployee(SystemRole.Ceo);
        var repo = new StubEmployees();
        repo.Store[ceo.Id] = ceo;
        var uc = new UserManagementUseCase(repo, new FixedClock(T0), new NoopDispatcher(), new RecordingAudit());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.DeactivateAsync(Tenant, hr, ceo.Id, "əsassız qərar səbəbi"));
    }

    [Fact]
    public async Task Cannot_Deactivate_Own_Account()
    {
        // Sistemin son adminini itirmək riski.
        var hr = WithFlag(SystemRole.HrAdmin, Permission.CanManageEmployees);
        var repo = new StubEmployees();
        repo.Store[hr.Id] = hr;
        var uc = new UserManagementUseCase(repo, new FixedClock(T0), new NoopDispatcher(), new RecordingAudit());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.DeactivateAsync(Tenant, hr, hr.Id, "kifayət qədər uzun səbəb"));
    }

    [Fact]
    public async Task Reset_Password_Marks_Must_Change()
    {
        // Admin təyin etdiyi şifrə ilk girişdə DƏYİŞMƏLİDİR (SPEC bölmə 2).
        var hr = WithFlag(SystemRole.HrAdmin, Permission.CanResetPassword);
        var subject = MakeEmployee(SystemRole.Seller);
        subject.MarkPasswordSet(); // must_change=false
        var repo = new StubEmployees();
        repo.Store[subject.Id] = subject;
        var audit = new RecordingAudit();
        var uc = new UserManagementUseCase(repo, new FixedClock(T0), new NoopDispatcher(), audit);
        await uc.ResetPasswordAsync(Tenant, hr, subject.Id, "argon2:hash");
        Assert.True(subject.MustChangePassword);
        Assert.Contains(("employee.password_reset", hr.Id), audit.Entries);
    }

    [Fact]
    public async Task Reactivate_Is_Idempotent_On_Active_Employee()
    {
        // Artıq aktiv hesabda audit sətri YAZILMIR — jurnalı yanıltmasın.
        var hr = WithFlag(SystemRole.HrAdmin, Permission.CanManageEmployees);
        var subject = MakeEmployee(SystemRole.Seller);
        var repo = new StubEmployees();
        repo.Store[subject.Id] = subject;
        var audit = new RecordingAudit();
        var uc = new UserManagementUseCase(repo, new FixedClock(T0), new NoopDispatcher(), audit);
        await uc.ReactivateAsync(Tenant, hr, subject.Id, "artıq aktiv idi");
        Assert.DoesNotContain(("employee.reactivated", hr.Id), audit.Entries);
    }

    [Fact]
    public async Task Change_Position_Revokes_Anti_Fraud_Overrides()
    {
        // Rol Mağaza Menecerinə düşəndə kamera-only override-lar silinir.
        var root = MakeEmployee(SystemRole.Root);
        var subject = MakeEmployee(SystemRole.HrAdmin);
        subject.ApplyOverride(new PermissionOverride(
            Permission.CanApproveDualControlOverride, PermissionEffect.Grant, GrantedBy: root.Id));
        var repo = new StubEmployees();
        repo.Store[subject.Id] = subject;
        var audit = new RecordingAudit();
        var uc = new UserManagementUseCase(repo, new FixedClock(T0), new NoopDispatcher(), audit);

        var storeMgrPosition = Position.CreateSystemRole(SystemRole.StoreManager);
        await uc.ChangePositionAsync(Tenant, root, subject.Id, storeMgrPosition);

        Assert.Contains(("employee.anti_fraud_overrides_revoked", root.Id), audit.Entries);
    }

    private static Employee WithFlag(SystemRole role, Permission permission)
    {
        var e = MakeEmployee(role);
        e.ApplyOverride(new PermissionOverride(permission, PermissionEffect.Grant, GrantedBy: e.Id));
        return e;
    }

    private sealed class StubEmployees : IEmployeeRepository
    {
        public Dictionary<Guid, Employee> Store { get; } = new();
        public (string? PasswordHash, string? PinHash, int Pepper) LastCreds { get; private set; }

        public Task<Employee?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(Store.TryGetValue(id, out var e) ? e : null);
        public Task<Employee?> GetByUsernameAsync(Guid t, string u, CancellationToken ct = default) =>
            Task.FromResult<Employee?>(null);
        public Task<IReadOnlyList<Employee>> FindPinCandidatesAsync(Guid t, Guid s, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Employee>>(Array.Empty<Employee>());
        public Task SaveAsync(Employee e, CancellationToken ct = default)
        {
            Store[e.Id] = e;
            return Task.CompletedTask;
        }
        public Task UpdateCredentialsAsync(Guid id, string? pw, string? pin, int pepper, CancellationToken ct = default)
        {
            LastCreds = (pw, pin, pepper);
            return Task.CompletedTask;
        }
        public Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult<(string?, int)>((null, 1));
    }
}
