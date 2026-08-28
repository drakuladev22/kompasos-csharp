using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;
using static KompasOS.Core.Tests.HrTestSupport;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 7 — EmployeeDocumentsUseCase invariantları (HR/Users cluster).</summary>
public class EmployeeDocumentsUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task Seller_Denied()
    {
        var seller = MakeEmployee(SystemRole.Seller);
        var uc = MakeUc();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            uc.AddAsync(Tenant, seller, Emp, "MUQAVILE", "M1", null, null, isBlocking: true));
    }

    [Fact]
    public async Task HrAdmin_With_Flag_Adds_Document()
    {
        var hr = HrWithFlag();
        var repo = new StubDocs();
        var uc = new EmployeeDocumentsUseCase(repo, new FixedClock(T0), new NoopDispatcher(), new RecordingAudit());
        var doc = await uc.AddAsync(Tenant, hr, Emp, "SANITAR", "S9", null, new DateOnly(2027, 1, 1), isBlocking: true);
        Assert.Equal("SANITAR", doc.DocType);
        Assert.Single(repo.Store);
    }

    [Fact]
    public async Task Deactivate_Requires_Sufficient_Reason()
    {
        var hr = HrWithFlag();
        var repo = new StubDocs();
        var uc = new EmployeeDocumentsUseCase(repo, new FixedClock(T0), new NoopDispatcher(), new RecordingAudit());
        var doc = await uc.AddAsync(Tenant, hr, Emp, "MUQAVILE", null, null, null, isBlocking: false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => uc.DeactivateAsync(Tenant, hr, doc.Id, "ok"));
    }

    [Fact]
    public async Task Deactivate_Succeeds_With_Valid_Reason()
    {
        var hr = HrWithFlag();
        var repo = new StubDocs();
        var uc = new EmployeeDocumentsUseCase(repo, new FixedClock(T0), new NoopDispatcher(), new RecordingAudit());
        var doc = await uc.AddAsync(Tenant, hr, Emp, "MUQAVILE", null, null, null, isBlocking: false);
        await uc.DeactivateAsync(Tenant, hr, doc.Id, "Səhv növ seçilmişdi");
        Assert.False(doc.IsActive);
    }

    [Fact]
    public async Task ListExpiring_Returns_Empty_On_Untrusted_Clock()
    {
        var uc = new EmployeeDocumentsUseCase(new StubDocs(),
            new FixedClock(T0, TimeTrustLevel.Untrusted), new NoopDispatcher(), new RecordingAudit());
        Assert.Empty(await uc.ListExpiringAsync(Tenant));
    }

    private static Employee HrWithFlag()
    {
        var hr = MakeEmployee(SystemRole.HrAdmin);
        hr.ApplyOverride(new PermissionOverride(Permission.CanManageEmployees, PermissionEffect.Grant, GrantedBy: hr.Id));
        return hr;
    }

    private static EmployeeDocumentsUseCase MakeUc() =>
        new(new StubDocs(), new FixedClock(T0), new NoopDispatcher(), new RecordingAudit());

    private sealed class StubDocs : IEmployeeDocumentRepository
    {
        public Dictionary<Guid, EmployeeDocument> Store { get; } = new();
        public Task<EmployeeDocument?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(Store.TryGetValue(id, out var d) ? d : null);
        public Task<IReadOnlyList<EmployeeDocument>> ListForEmployeeAsync(Guid t, Guid emp, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EmployeeDocument>>(Array.Empty<EmployeeDocument>());
        public Task<IReadOnlyList<EmployeeDocument>> ListBlockingForEmployeeAsync(Guid t, Guid emp, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EmployeeDocument>>(Array.Empty<EmployeeDocument>());
        public Task<IReadOnlyList<EmployeeDocument>> ListExpiringAsync(Guid t, DateOnly asOf, int wd, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EmployeeDocument>>(Array.Empty<EmployeeDocument>());
        public Task SaveAsync(EmployeeDocument d, CancellationToken ct = default)
        {
            Store[d.Id] = d;
            return Task.CompletedTask;
        }
    }
}
