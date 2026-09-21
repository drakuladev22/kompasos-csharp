using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// VƏZİFƏ SİYAHISINDA HƏR KOD BİR DƏFƏ GÖRÜNÜR.
///
/// <para>
/// <b>Nə sınmışdı (QA iş günü ssenarisində tapıldı, 2026-09-21).</b>
/// <c>ListForTenantAsync</c> sorğusu QƏSDƏN həm tenant-ın öz vəzifələrini, həm də sistem
/// şablonlarını (<c>tenant_id IS NULL</c>) gətirir — yeni şirkətdə şablon hələ
/// kopyalanmamış ola bilər. Kopyalandıqdan sonra isə hər kod İKİ dəfə qayıdırdı.
/// </para>
///
/// <para>
/// İstifadəçi bunu birbaşa görürdü: «Rol İdarəetməsi» 7 rol əvəzinə 14 sətir, «Yeni işçi»
/// dialoqunun vəzifə siyahısı hər adı iki dəfə. Daha pisi — siyahıdan ŞABLON seçilsəydi,
/// işçi heç bir şirkətə aid olmayan vəzifəyə bağlanardı.
/// </para>
///
/// <para>
/// <b>Niyə bu test bazasızdır:</b> süzgəc saf funksiyadır (<c>DeduplicateAgainstSystemTemplates</c>),
/// ona görə qərarın özü birbaşa yoxlanılır — canlı baza tələb etsəydi qapı CI-də işləməzdi.
/// </para>
/// </summary>
public class PositionListHasNoDuplicateCodesTests
{
    private static readonly Guid Tenant = Guid.Parse("0acfb881-e084-41f0-80cc-e7fc90950142");

    private static List<Position> Filter(List<Position> rows, TenantScope scope)
    {
        var method = typeof(SupabasePositionRepository).GetMethod(
            "DeduplicateAgainstSystemTemplates", BindingFlags.NonPublic | BindingFlags.Static);

        Assert.NotNull(method);
        return (List<Position>)method!.Invoke(null, new object[] { rows, scope })!;
    }

    private static Position Make(string code, Guid? tenantId, SystemRole role) =>
        new(Guid.NewGuid(), code, code, role, tenantId, isSystem: true);

    [Fact]
    public void A_tenant_copy_hides_the_system_template_with_the_same_code()
    {
        var rows = new List<Position>
        {
            Make("CEO", null, SystemRole.Ceo),        // sistem şablonu
            Make("CEO", Tenant, SystemRole.Ceo),      // tenant nüsxəsi
            Make("SATICI", null, SystemRole.Seller),
            Make("SATICI", Tenant, SystemRole.Seller),
        };

        var result = Filter(rows, TenantScope.Create(Tenant));

        Assert.Equal(2, result.Count);
        Assert.All(result, p => Assert.Equal(Tenant, p.TenantId));
    }

    /// <summary>
    /// Nüsxəsi OLMAYAN kod üçün şablon qalır — yeni şirkət hələ seed olunmamış ola bilər
    /// və siyahının boş qalması vəzifə təyin etməyi tamamilə bloklayardı.
    /// </summary>
    [Fact]
    public void A_template_without_a_tenant_copy_is_kept()
    {
        var rows = new List<Position>
        {
            Make("CEO", Tenant, SystemRole.Ceo),
            Make("HR_ADMIN", null, SystemRole.HrAdmin),   // hələ kopyalanmayıb
        };

        var result = Filter(rows, TenantScope.Create(Tenant));

        Assert.Equal(2, result.Count);
        Assert.Contains(result, p => p.Code == "HR_ADMIN" && p.TenantId is null);
    }

    /// <summary>
    /// Root (cross-tenant) oxusunda süzgəc TƏTBİQ EDİLMİR: orada eyni kodlu sətirlər
    /// FƏRQLİ şirkətlərə aiddir və birini gizlətmək məlumat itkisi olardı.
    /// </summary>
    [Fact]
    public void The_cross_tenant_root_listing_is_left_untouched()
    {
        var other = Guid.NewGuid();
        var rows = new List<Position>
        {
            Make("CEO", null, SystemRole.Ceo),
            Make("CEO", Tenant, SystemRole.Ceo),
            Make("CEO", other, SystemRole.Ceo),
        };

        var result = Filter(rows, TenantScope.Root);

        Assert.Equal(3, result.Count);
    }
}
