using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Offboarding;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Offboarding;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 13 D9: OffboardingChecklistUseCase XÜSUSİ StoreScope tələbi.
// Offboarding HR proseduresidir — AllStores mütləq.
#pragma warning disable CS0618

public class OffboardingChecklistStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d8a0");
    private static readonly Guid Store1 = new("11111111-0000-0000-0000-00000000d8a0");
    private static readonly Guid Emp = new("cccccccc-0000-0000-0000-00000000d8a0");
    private static readonly Guid Actor = new("bbbbbbbb-0000-0000-0000-00000000d8a0");

    [Fact]
    public async Task AllStores_HR_Create_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        // Bəndsiz sadə checklist — struktur scope check-i doğrulamaq üçün kifayətdir.
        var r = await uc.CreateAsync(scope, Tenant, Emp, Actor, Array.Empty<OffboardingChecklistItem>());

        Assert.Equal(OffboardingOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task ForStores_Create_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { Store1 });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.CreateAsync(scope, Tenant, Emp, Actor, Array.Empty<OffboardingChecklistItem>()));

        Assert.Equal("offboarding.create", ex.Operation);
    }

    [Fact]
    public async Task SingleStore_AnswerItem_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), Store1);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.AnswerItemAsync(scope, Tenant, Guid.NewGuid(), Guid.NewGuid(), passed: true));

        Assert.Equal("offboarding.answer_item", ex.Operation);
    }

    [Fact]
    public async Task ForStores_Complete_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { Store1 });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.CompleteAsync(scope, Tenant, Guid.NewGuid(), Actor));

        Assert.Equal("offboarding.complete", ex.Operation);
    }

    private static OffboardingChecklistUseCase MakeUc() =>
        new(new StubRepo(), new FakeClock(), new NoopEvents(), new NoopAudit());

    private sealed class StubRepo : IOffboardingChecklistRepository
    {
        public Task<EmployeeOffboardingChecklist?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult<EmployeeOffboardingChecklist?>(null);
        public Task<EmployeeOffboardingChecklist?> FindOpenForEmployeeAsync(Guid t, Guid empId, CancellationToken ct = default) =>
            Task.FromResult<EmployeeOffboardingChecklist?>(null);
        public Task SaveAsync(EmployeeOffboardingChecklist c, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopEvents : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
