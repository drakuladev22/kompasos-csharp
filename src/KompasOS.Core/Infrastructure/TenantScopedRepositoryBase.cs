using System;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Infrastructure;

/// <summary>
/// Tenant-scope məcburi olan repository-lər üçün abstract base.
/// <para>
/// <b>Niyə Core-da (Infrastructure-da deyil):</b> assertion domen struktur zəmanətidir
/// (SEC-008), Npgsql və ya konkret DB texnologiyasından asılı deyil. Base-i Core-a qoymaqla
/// InMemoryStores test-repolarına da eyni yoxlamanı tətbiq edə bilirik və Infrastructure
/// qatı Core-a bilir — qat sırası pozulmur.
/// </para>
/// <para>
/// <b>Batch B-də istifadə:</b> 21 Supabase adapter-i bu-dan törənəcək və hər DML-dən
/// ƏVVƏL <see cref="AssertTenantMatch"/> çağıracaq (`GetThreadAsync` tipli scope-suz
/// oxumaların qapadılması). Cari iterasiyada (Batch A) yalnız base yaradılır.
/// </para>
/// </summary>
public abstract class TenantScopedRepositoryBase
{
    /// <summary>
    /// Verilmiş sətir/entity-nin tenant sahəsi cari scope ilə uyğundurmu?
    /// Uyğunsuzluqda <see cref="TenantMismatchException"/> atılır (fail-closed) —
    /// null qaytarma və ya sükutlu filter DEYİL, çünki cross-tenant leakage cəhdi
    /// audit izində görünməlidir.
    /// </summary>
    /// <param name="scope">Aktorun cari tenant scope-u (adətən <c>ICurrentActorContext.CurrentScope</c>).</param>
    /// <param name="entityTenantId">Yazılmış/oxunmuş sətrin <c>tenant_id</c> dəyəri.</param>
    /// <param name="operation">Audit üçün əməliyyat adı (məs. <c>"fine.get_by_id"</c>).</param>
    protected static void AssertTenantMatch(TenantScope scope, Guid entityTenantId, string operation)
    {
        if (scope is null)
            throw new ArgumentNullException(nameof(scope));

        // Root aktoru bilərəkdən cross-tenant əməliyyat edə bilər (vendor analytics və s.).
        // Assert daxilindəki Root branch-i burada təkrar yazılmır — TenantScope.Assert özü idarə edir.
        scope.Assert(entityTenantId, operation);
    }
}
