using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.FieldReports;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.FieldReports;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 13 D9: FieldReportUseCase StoreScope integration.
// Report storeId aktorun scope-unda olmalıdır (Submit + Close).
#pragma warning disable CS0618

public class FieldReportStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d8b0");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-00000000d8b0");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-00000000d8b0");
    private static readonly Guid Reporter = new("cccccccc-0000-0000-0000-00000000d8b0");

    [Fact]
    public async Task ForStores_öz_mağaza_Submit_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var r = await uc.SubmitAsync(scope, Tenant, "STORE_AUDIT", "GENERAL", ManagerStore, Reporter, "detallı təsvir burada yazılır və uzundur");

        Assert.Equal(FieldReportOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task ForStores_başqa_mağaza_Submit_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.SubmitAsync(scope, Tenant, "STORE_AUDIT", "GENERAL", OtherStore, Reporter, "detallı təsvir burada yazılır və uzundur"));

        Assert.Equal("field_report.submit", ex.Operation);
        Assert.Equal(OtherStore, ex.AttemptedStoreId);
    }

    [Fact]
    public async Task AllStores_hər_mağaza_Submit_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var r = await uc.SubmitAsync(scope, Tenant, "INCIDENT", "SAFETY", OtherStore, Reporter, "detallı təsvir burada yazılır və uzundur");

        Assert.Equal(FieldReportOutcome.Ok, r.Outcome);
    }

    [Fact]
    public async Task SingleStore_başqa_mağaza_Close_atılır()
    {
        var uc = MakeUc();
        var hrScope = StoreScope.AllStores(TenantScope.ForTests(Tenant));
        var created = await uc.SubmitAsync(hrScope, Tenant, "STORE_AUDIT", "GENERAL", OtherStore, Reporter, "detallı təsvir burada yazılır və uzundur");
        var reportId = created.Report!.Id;

        var camScope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), ManagerStore);
        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.CloseAsync(camScope, Tenant, reportId, FieldReportStatus.Resolved, Reporter, "yekun qeyd burada verilir"));

        Assert.Equal("field_report.close", ex.Operation);
    }

    private static FieldReportUseCase MakeUc() =>
        new(new InMemoryRepo(), new FakeClock(), new NoopEvents(), new NoopAudit(), AlwaysAllowPermissions.Instance);

    private sealed class InMemoryRepo : IFieldReportRepository
    {
        private readonly Dictionary<(Guid, Guid), FieldReport> _s = new();
        public Task<FieldReport?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(_s.TryGetValue((t, id), out var v) ? v : null);
        public Task SaveAsync(FieldReport r, CancellationToken ct = default)
        { _s[(r.TenantId, r.Id)] = r; return Task.CompletedTask; }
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
