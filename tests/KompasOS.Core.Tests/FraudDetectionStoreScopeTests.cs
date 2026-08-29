using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

// Batch D — Wave 13 D8: FraudDetectionUseCase XÜSUSİ StoreScope tələbi.
// Fraud (dublikat + collusion) şəbəkə-miqyaslıdır — AllStores mütləq;
// tək-mağaza (ForStores/SingleStore) scope-u ilə çağırılsa StoreScopeViolationException atılır.
#pragma warning disable CS0618

public class FraudDetectionStoreScopeTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-0000-0000-0000-00000000d800");
    private static readonly Guid Store1 = new("11111111-0000-0000-0000-00000000d800");
    private static readonly Guid Emp1 = new("cccccccc-0000-0000-0000-00000000d801");
    private static readonly Guid Emp2 = new("dddddddd-0000-0000-0000-00000000d802");

    [Fact]
    public async Task AllStores_HR_FindDuplicates_uğurlu()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var result = await uc.FindDuplicatesAsync(scope, new float[] { 1, 0, 0 });

        Assert.NotNull(result);
    }

    [Fact]
    public async Task ForStores_Store_Manager_FindDuplicates_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { Store1 });

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.FindDuplicatesAsync(scope, new float[] { 1, 0, 0 }));

        Assert.Equal("fraud.find_duplicates", ex.Operation);
        Assert.True(ex.IsSecurityCritical);
    }

    [Fact]
    public async Task SingleStore_Camera_ScoreCollusion_atılır()
    {
        var uc = MakeUc();
        var scope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), Store1);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.ScoreCollusionAsync(scope, Emp1, Emp2));

        Assert.Equal("fraud.score_collusion", ex.Operation);
    }

    [Fact]
    public async Task AllStores_ScoreCollusion_null_qaytarır_baseline_yoxdursa()
    {
        var uc = MakeUc();
        var scope = StoreScope.AllStores(TenantScope.ForTests(Tenant));

        var result = await uc.ScoreCollusionAsync(scope, Emp1, Emp2);

        Assert.Null(result);
    }

    private static FraudDetectionUseCase MakeUc() =>
        new(new EmptyEmbeddings(), new EmptyBehavior(), new NoopAudit());

    private sealed class EmptyEmbeddings : IEmbeddingStore
    {
        public async IAsyncEnumerable<EmbeddingRow> EnumerateActiveAsync([EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    private sealed class EmptyBehavior : IBehaviorStore
    {
        public Task<double[]?> GetBaselineAsync(Guid empId, CancellationToken ct = default) => Task.FromResult<double[]?>(null);
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
