using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 13 D8: AttendanceReportUseCase StoreScope integration.
// Store Manager öz mağazasının hesabatını export edə bilər; başqa mağaza qadağandır.
#pragma warning disable CS0618

public class AttendanceReportStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d830");
    private static readonly Guid ManagerStore = new("11111111-0000-0000-0000-00000000d830");
    private static readonly Guid OtherStore = new("22222222-0000-0000-0000-00000000d830");

    [Fact]
    public async Task AllStores_HR_hər_mağazanın_hesabatını_götürür()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var bytes = await uc.ExportMonthlyAsync(scope, ManagerStore, 2026, 3);

        Assert.NotNull(bytes);
    }

    [Fact]
    public async Task ForStores_öz_mağaza_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var bytes = await uc.ExportMonthlyAsync(scope, ManagerStore, 2026, 3);

        Assert.NotNull(bytes);
    }

    [Fact]
    public async Task ForStores_başqa_mağaza_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { ManagerStore });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ExportMonthlyAsync(scope, OtherStore, 2026, 3));

        Assert.Equal("attendance.export_monthly", ex.Operation);
        Assert.Equal(OtherStore, ex.AttemptedStoreId);
    }

    [Fact]
    public async Task SingleStore_başqa_mağaza_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), ManagerStore);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ExportMonthlyAsync(scope, OtherStore, 2026, 3));

        Assert.True(ex.IsSecurityCritical);
    }

    private static AttendanceReportUseCase MakeUc() =>
        new(new StubQuery(), new StubExporter());

    private sealed class StubQuery : IAttendanceQueryStore
    {
        public Task<IReadOnlyList<AttendanceRow>> GetMonthlyAsync(Guid storeId, int year, int month, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AttendanceRow>>(Array.Empty<AttendanceRow>());
    }

    private sealed class StubExporter : IReportExporter
    {
        public Task<byte[]> ToExcelAsync<T>(IReadOnlyList<T> rows, string sheetName, CancellationToken ct = default) =>
            Task.FromResult(new byte[] { 1, 2, 3 });
    }
}

#pragma warning restore CS0618
