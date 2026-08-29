using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 13 D8: TaskWorkflowUseCase StoreScope integration.
// Task-ın optional storeId-si varsa scope yoxlanılır (cross-store leakage qadağandır);
// storeId=null (şəbəkə tapşırığı) üçün check atlanır.
#pragma warning disable CS0618

public class TaskWorkflowStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d820");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-00000000d820");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-00000000d820");
    private static readonly Guid Assignee = new("cccccccc-0000-0000-0000-00000000d820");
    private static readonly Guid AssignedBy = new("dddddddd-0000-0000-0000-00000000d820");

    [Fact]
    public async Task ForStores_öz_mağazasına_assign_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var result = await uc.AssignAsync(
            scope, Tenant, "təmizlik", Assignee, AssignedBy,
            new DateTimeOffset(2026, 4, 1, 12, 0, 0, TimeSpan.Zero),
            storeId: ManagerStore);

        Assert.Equal(TaskWorkflowOutcome.Ok, result.Outcome);
    }

    [Fact]
    public async Task ForStores_başqa_mağazaya_assign_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.AssignAsync(scope, Tenant, "təmizlik", Assignee, AssignedBy,
                new DateTimeOffset(2026, 4, 1, 12, 0, 0, TimeSpan.Zero),
                storeId: OtherStore));

        Assert.Equal("task.assign", ex.Operation);
    }

    [Fact]
    public async Task ForStores_storeId_null_scope_atlanır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        // storeId=null (şəbəkə tapşırığı) — scope check atlanır.
        var result = await uc.AssignAsync(
            scope, Tenant, "şəbəkə xəbərdarlığı", Assignee, AssignedBy,
            new DateTimeOffset(2026, 4, 1, 12, 0, 0, TimeSpan.Zero),
            storeId: null);

        Assert.Equal(TaskWorkflowOutcome.Ok, result.Outcome);
    }

    [Fact]
    public async Task SingleStore_başqa_mağazadan_approve_atılır()
    {
        var uc = MakeUc();
        // HR ilə OtherStore-a bağlı task yaradırıq
        var hrScope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var created = await uc.AssignAsync(hrScope, Tenant, "insident", Assignee, AssignedBy,
            new DateTimeOffset(2026, 4, 1, 12, 0, 0, TimeSpan.Zero),
            storeId: OtherStore);
        var taskId = created.Task!.Id;

        var cameraScope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), ManagerStore);
        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ApproveEvidenceAsync(cameraScope, Tenant, taskId, Guid.NewGuid()));

        Assert.Equal("task.approve_evidence", ex.Operation);
    }

    private static TaskWorkflowUseCase MakeUc() =>
        new(new InMemoryTaskRepo(), new FakeClock(), new NoopEvents(), new NoopAudit());

    private sealed class InMemoryTaskRepo : ITaskRepository
    {
        private readonly Dictionary<(Guid, Guid), TaskItem> _store = new();
        public Task<TaskItem?> GetByIdAsync(Guid tenantId, Guid taskId, CancellationToken ct = default) =>
            Task.FromResult(_store.TryGetValue((tenantId, taskId), out var t) ? t : null);
        public Task<IReadOnlyList<TaskItem>> ListOverdueUnescalatedAsync(Guid tenantId, DateTimeOffset now, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TaskItem>>(Array.Empty<TaskItem>());
        public Task SaveAsync(TaskItem task, CancellationToken ct = default)
        { _store[(task.TenantId, task.Id)] = task; return Task.CompletedTask; }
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
