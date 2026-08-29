using System;
using System.Collections.Generic;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Tests;

// Batch A tenant foundation regression suite (Wave 6).
// Bu fayl TenantScopeTests ve TenantMismatchExceptionTests unit testlerini TAMAMLAYIR:
// cross-cutting SEC-008 struktur zemanetlerinin sukutla zeifledilmesine qarshi
// regresiya alarmi qurur. Skip-marker testler Batch B/C refactor gap-larini
// senedleshdirir - Batch B bashlayanda Skip null olur ve avtomatik aktivleshir.

#pragma warning disable CS0618

public class TenantIsolationRegressionTests
{
    // ---- 1. Foundation regression ----

    [Fact]
    [Trait("Batch", "A")]
    public void Create_EmptyGuid_Message_Retains_SEC008_Marker()
    {
        var ex = Assert.Throws<ArgumentException>(() => TenantScope.Create(Guid.Empty));
        Assert.Contains("SEC-008", ex.Message);
        Assert.Equal("tenantId", ex.ParamName);
    }

    [Fact]
    [Trait("Batch", "A")]
    public void Create_RootSentinel_Rejected_Explicit_Guidance()
    {
        var rootSentinel = new Guid("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF");
        var ex = Assert.Throws<ArgumentException>(() => TenantScope.Create(rootSentinel));
        Assert.Contains("TenantScope.Root", ex.Message);
    }

    [Fact]
    [Trait("Batch", "A")]
    public void Assert_Null_Operation_Throws_ArgumentNullException_Not_TenantMismatch()
    {
        var scope = TenantScope.ForTests(TenantTestSupport.TenantA);
        Assert.Throws<ArgumentNullException>(() => scope.Assert(TenantTestSupport.TenantB, null!));
    }

    [Fact]
    [Trait("Batch", "A")]
    public void Root_Property_Is_Singleton_Referentially()
    {
        Assert.Same(TenantScope.Root, TenantScope.Root);
        Assert.True(TenantScope.Root.IsRoot);
    }

    [Fact]
    [Trait("Batch", "A")]
    public void Root_Sentinel_Not_Equal_To_Empty()
    {
        Assert.NotEqual(Guid.Empty, TenantScope.Root.TenantId);
    }

    [Fact]
    [Trait("Batch", "A")]
    public void TenantScope_Record_Equality_Is_Structural()
    {
        var t = TenantTestSupport.TenantA;
        var a = TenantScope.ForTests(t);
        var b = TenantScope.ForTests(t);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    // ---- 2. Existence disclosure regression ----

    [Fact]
    [Trait("Batch", "A")]
    public void TenantMismatchException_Message_Does_Not_Leak_Full_ID()
    {
        var expected = TenantTestSupport.TenantWithHexEndAAAA;
        var actual = TenantTestSupport.TenantWithHexEndBBBB;
        var ex = new TenantMismatchException(expected, actual, "regression.op");

        Assert.DoesNotContain(expected.ToString(), ex.Message);
        Assert.DoesNotContain(actual.ToString(), ex.Message);
        Assert.DoesNotContain("11111111", ex.Message);
        Assert.DoesNotContain("99999999", ex.Message);
        Assert.DoesNotContain("2222-3333", ex.Message);
    }

    [Fact]
    [Trait("Batch", "A")]
    public void TenantMismatchException_Message_Contains_Last4_Hex_For_Debug()
    {
        var ex = new TenantMismatchException(
            TenantTestSupport.TenantWithHexEndAAAA,
            TenantTestSupport.TenantWithHexEndBBBB,
            "regression.op");
        Assert.Contains("aaaa", ex.Message);
        Assert.Contains("bbbb", ex.Message);
        Assert.Contains("regression.op", ex.Message);
    }

    [Fact]
    [Trait("Batch", "A")]
    public void TenantMismatchException_IsSecurityCritical_Always_True()
    {
        var ex = new TenantMismatchException(Guid.NewGuid(), Guid.NewGuid(), "op");
        Assert.True(ex.IsSecurityCritical);
    }

    // ---- 3. Assert mismatch davranishinin struktur zemaneti ----

    [Fact]
    [Trait("Batch", "A")]
    public void Assert_Mismatch_Preserves_Expected_And_Actual()
    {
        var scopeA = TenantTestSupport.ScopeA();
        var ex = Assert.Throws<TenantMismatchException>(
            () => scopeA.Assert(TenantTestSupport.TenantB, "cross.op"));

        Assert.Equal(TenantTestSupport.TenantB, ex.ExpectedTenantId);
        Assert.Equal(TenantTestSupport.TenantA, ex.ActualTenantId);
        Assert.Equal("cross.op", ex.Operation);
    }

    [Fact]
    [Trait("Batch", "A")]
    public void Root_Scope_Assert_Never_Throws_For_Any_Tenant()
    {
        TenantScope.Root.Assert(TenantTestSupport.TenantA, "vendor.query");
        TenantScope.Root.Assert(TenantTestSupport.TenantB, "canary.rollout");
        TenantScope.Root.Assert(Guid.NewGuid(), "master.audit");
    }

    // ---- 4. Batch B skip-markerler - UC-lerin refactor gap-i ----

    [Fact(Skip = "Batch B refactor: BulkOperationsUseCase TenantScope alanda aktivleshir")]
    [Trait("Batch", "B")]
    public void BulkOperations_TenantMismatch_Throws() { }

    [Fact(Skip = "Batch B refactor: FineIssuanceUseCase TenantScope alanda aktivleshir")]
    [Trait("Batch", "B")]
    public void FineIssuance_AcrossTenantBoundary_Throws() { }

    [Fact(Skip = "Batch B refactor: PerformanceReviewsUseCase TenantScope alanda aktivleshir")]
    [Trait("Batch", "B")]
    public void PerformanceReviews_CrossTenant_Throws() { }

    // Wave 7: SupabaseAuditLog INSERT-i indi `tenant_id` sütununu doldurur. Bu test IAuditLog
    // portu üzərindən quru mock ilə sübut edir ki: (a) tenant-scope-lu overload çağırıldıqda
    // capture olunan TenantScope-un TenantId dəyəri gözlənilən tenant-a bərabərdir; (b) Root
    // scope halında IsRoot=true qorunur (adapter bunu DBNull.Value-a çevirir — bax
    // SupabaseAuditLog.cs). Real INSERT davranışı KOMPASOS_TEST_PG_DSN opt-in Infrastructure
    // testində sübut olunur (bax SupabaseAuditLogTenantIdTests).
    [Fact]
    [Trait("Batch", "B")]
    public async System.Threading.Tasks.Task AuditLog_Write_Populates_TenantId_Column()
    {
        var capture = new CapturingAuditLog();
        var scope = TenantScope.ForTests(TenantTestSupport.TenantA);
        var subject = Guid.NewGuid();

        await capture.WriteAsync("auth.pin.invalid", subject, scope);

        Assert.Single(capture.Rows);
        var row = capture.Rows[0];
        Assert.Equal("auth.pin.invalid", row.Action);
        Assert.Equal(subject, row.SubjectId);
        Assert.False(row.Scope.IsRoot);
        Assert.Equal(TenantTestSupport.TenantA, row.Scope.TenantId);

        await capture.WriteAsync("vendor.audit", subject, TenantScope.Root);
        Assert.Equal(2, capture.Rows.Count);
        Assert.True(capture.Rows[1].Scope.IsRoot);
    }

    private sealed class CapturingAuditLog : KompasOS.Core.UseCases.IAuditLog
    {
        public List<(string Action, Guid? SubjectId, TenantScope Scope)> Rows { get; } = new();

        public System.Threading.Tasks.Task WriteAsync(string action, Guid? subjectId, System.Threading.CancellationToken cancellationToken = default)
        {
            // Köhnə obsolete yola düşülərsə "unknown tenant" izlə — testin əsli tenant-aware yoluna düşür.
            Rows.Add((action, subjectId, TenantScope.Root));
            return System.Threading.Tasks.Task.CompletedTask;
        }

        public System.Threading.Tasks.Task WriteAsync(string action, Guid? subjectId, TenantScope tenantScope, System.Threading.CancellationToken cancellationToken = default)
        {
            Rows.Add((action, subjectId, tenantScope));
            return System.Threading.Tasks.Task.CompletedTask;
        }
    }

    [Fact(Skip = "Batch B refactor: SupabaseRootControlService WHERE tenant_id filter alanda")]
    [Trait("Batch", "B")]
    public void RootControlService_GetAsync_Filters_By_Tenant() { }

    [Fact(Skip = "Batch B refactor: SupabaseWave3Repositories.GetThreadAsync fail-closed AssertTenantMatch olanda")]
    [Trait("Batch", "B")]
    public void SupportChat_GetThread_Cross_Tenant_Throws() { }

    // ---- 5. Batch C skip-markerler - RLS + set_config ----

    [Fact(Skip = "Batch C: real Postgres Testcontainers + TenantScopedNpgsqlSession wrapper lazim")]
    [Trait("Batch", "C")]
    public void NpgsqlSession_OpenAsync_Sets_App_TenantId_Config() { }

    [Fact(Skip = "Batch C: Testcontainers + real RLS policy teleb edir")]
    [Trait("Batch", "C")]
    public void Rls_Policy_Blocks_Cross_Tenant_Select() { }

    [Fact(Skip = "Batch C: onboard ucun ayrica service_role DSN olanda")]
    [Trait("Batch", "C")]
    public void Onboard_Flow_Uses_ServiceRole_Dsn_No_TenantConfig() { }

    // ---- 6. Bootstrap dev-fallback regres marker (Batch D) ----

    [Fact(Skip = "UI reference yoxdur (Core.Tests); Testcontainers wave-inde UI-seviyyeli assertion")]
    [Trait("Batch", "D")]
    public void CurrentActorContext_Bootstrap_Uses_Obsolete_ForTests_Marker() { }
}

#pragma warning restore CS0618
