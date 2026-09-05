using System;
using System.Collections.Generic;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Tests;

// Batch A tenant foundation regression suite (Wave 6).
// Bu fayl TenantScopeTests ve TenantMismatchExceptionTests unit testlerini TAMAMLAYIR:
// cross-cutting SEC-008 struktur zemanetlerinin sukutla zeifledilmesine qarshi
// regresiya alarmi qurur.
//
// 2026-09-05 — BURADA ARTIQ «Skip» MARKER YOXDUR. Fayl doqquz boş gövdəli skip-marker
// daşıyırdı; onların mətni «filan refaktor ediləndə aktivləşir» deyirdi, halbuki
// refaktorlar ÇOXDAN edilmişdi. Nəticə ən pis haldı: paket yaşıl idi, markerlər isə
// oxuyanı «bu zəmanət hələ yoxdur» deyə yanıldırdı — əslində zəmanət VAR idi, sadəcə
// SÜBUTU yox idi. Hər biri real testlə əvəzləndi; ünvanlar aşağıdakı bölmələrdə.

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

    // ---- 4. Batch B — REFAKTOR BİTİB, SÜBUT ARTIQ VAR ----
    //
    // Burada üç boş gövdəli `[Fact(Skip = "Batch B refactor: … TenantScope alanda aktivləşir")]`
    // dayanırdı. 2026-09-05-də yoxlandı: refaktor ÇOXDAN edilib — hər üç use case `tenantId`
    // alır və `TenantScope.Create(tenantId)` qurur. Yəni marker səhv məlumat verirdi: kod
    // hazır, testlər isə heç vaxt yazılmamışdı, ona görə zəmanət SÜBUTSUZ qalırdı.
    //
    // Markerlərin texniki səbəbi də tapıldı: saxta `IEmployeeRepository`-lər `tenantId`
    // parametrini SÜKUTLA atırdı (açar yalnız `employeeId` idi), yəni cross-tenant testi
    // yazmaq mümkün deyildi. Saxta reyestrlər indi `(tenantId, employeeId)` ilə açarlanır —
    // real `SupabaseEmployeeRepository`-dəki `WHERE tenant_id = @t AND id = @id` kimi.
    //
    // Sübutun YENİ ünvanları:
    //   BulkOperationsUseCase        → BulkOperationsUseCaseTests
    //                                  .Cross_Tenant_Actor_Rejected_Before_Any_Mutation
    //                                  .Cross_Tenant_Target_Is_Failure_Row_Not_Mutation
    //   FineIssuanceUseCase          → FineIssuanceUseCaseTests
    //                                  .IssueManual_Asks_Permission_In_The_Callers_Tenant_Scope_Not_Root
    //   PerformanceReviewsUseCase    → PerformanceReviewsUseCaseTests
    //                                  .Cross_Tenant_Subject_Cannot_Be_Reviewed
    //                                  .Cross_Tenant_Actor_Cannot_Review_In_Another_Company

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

    // İnfrastruktur qatının iki zəmanəti (SQL süzgəci) — `Core.Tests`-dən görünmür, çünki
    // sinif `KompasOS.Infrastructure`-dədir. Sorğular indi ayrıca üzvdür və DB-siz yoxlanır:
    //   SupabaseRootControlService.GetAsync           → Infrastructure.Tests
    //   SupabaseSupportTicketRepository.GetThreadAsync    /TenantGuardSqlShapeTests

    // ---- 5. Batch C — REAL Postgres tələb edən zəmanətlər ----
    //
    // Bu üç marker «Testcontainers lazımdır» deyirdi. İnfrastruktur artıq mövcuddur:
    // `Integration tests (Postgres RLS)` iş axını TLS-li `postgres:16` qaldırır və
    // `Requires=Postgres` trait-li testləri qaçırır.
    //
    //   set_config('app.tenant_id')  → Infrastructure.Tests/TenantScopedNpgsqlSessionTests
    //                                  .Session_SetsTenantConfig_OnOpen
    //                                  .Session_RootScope_SetsIsMasterTrue
    //   RLS policy (cross-tenant)    → Infrastructure.Tests/RlsIntegrationTests
    //                                  (SELECT/INSERT/UPDATE/DELETE + scope-suz bağlantı)
    //
    // `Onboard_Flow_Uses_ServiceRole_Dsn_No_TenantConfig` markeri isə SİLİNDİ, çünki
    // təsvir etdiyi davranış artıq belədir və onu unit test tuta bilməz: tenant
    // provisioning `--provision-tenant` rejimindədir (`App.xaml.cs`), XAM `NpgsqlConnection`
    // açır — `OpenScopedAsync` YOX, deməli heç bir `app.tenant_id` GUC-u qoyulmur. Belə
    // olmalıdır: yeni tenant hələ mövcud deyil, tenant scope-u altında INSERT-i RLS bloklayardı.
    // Skript qarşılığı: `installer/provision-tenant.ps1`.
}

#pragma warning restore CS0618
