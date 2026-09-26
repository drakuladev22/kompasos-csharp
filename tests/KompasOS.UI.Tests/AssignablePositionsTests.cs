using System;
using System.IO;
using System.Linq;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.UI.Services.Employees;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Vəzifə dəyişikliyi siyahısı — BAZADAKI vəzifələrdən, aktordan CİDDİ aşağı pillələr.
///
/// <para>
/// 2026-09-25 jurnalı: <c>23503 employees_position_id_fkey</c> — ekran seçilən rol üçün
/// yaddaşda təsadüfi ID-li vəzifə yaradırdı və baza onu tanımırdı. İndi siyahının hər
/// elementi bazadan gələn sətrin ÖZÜDÜR, yəni yazılan ID bazada mövcuddur.
/// </para>
/// </summary>
public class AssignablePositionsTests
{
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-0000-0000-0000-0000000000b1");

    private static Position Sys(SystemRole role) => Position.CreateSystemRole(role, Guid.NewGuid());

    private static readonly Position[] Catalog =
    {
        Sys(SystemRole.Root), Sys(SystemRole.Ceo), Sys(SystemRole.Admin), Sys(SystemRole.HrAdmin),
        Sys(SystemRole.StoreManager), Sys(SystemRole.CameraOperator), Sys(SystemRole.Seller),
    };

    [Fact]
    public void The_returned_positions_are_the_catalog_rows_themselves()
    {
        var offered = AssignablePositions.For(SystemRole.Ceo, Catalog);

        // Eyni obyekt/ID — yeni vəzifə UYDURULMUR.
        Assert.All(offered, p => Assert.Contains(Catalog, c => c.Id == p.Id));
    }

    [Fact]
    public void Ceo_is_offered_every_tier_below_it_but_never_root_or_itself()
    {
        var roles = AssignablePositions.For(SystemRole.Ceo, Catalog).Select(p => p.EffectiveSystemRole).ToList();

        Assert.DoesNotContain(SystemRole.Root, roles);
        Assert.DoesNotContain(SystemRole.Ceo, roles);
        Assert.Contains(SystemRole.Admin, roles);
        Assert.Contains(SystemRole.Seller, roles);
    }

    /// <summary>
    /// HR, Mağaza meneceri və Kamera operatoru EYNİ pillədədir — HR onlara vəzifə verə
    /// bilməz (Strict Hierarchy Guard). Əvvəlki siyahı enum sırası ilə müqayisə edirdi və
    /// HR-a «Mağaza meneceri» təklif olunurdu; use-case isə onu rədd edirdi.
    /// </summary>
    [Fact]
    public void Hr_is_not_offered_its_own_tier()
    {
        var roles = AssignablePositions.For(SystemRole.HrAdmin, Catalog).Select(p => p.EffectiveSystemRole).ToList();

        Assert.Equal(new[] { SystemRole.Seller }, roles);
    }

    [Fact]
    public void Inactive_positions_are_not_offered()
    {
        var retired = new Position(
            Guid.NewGuid(), "KASSIR_OLD", "Köhnə kassir", SystemRole.Seller,
            tenantId: Tenant, isStoreTier: true, isActive: false);

        var offered = AssignablePositions.For(SystemRole.Ceo, Catalog.Append(retired));

        Assert.DoesNotContain(offered, p => p.Id == retired.Id);
    }

    /// <summary>
    /// Sistem vəzifəsi bazadakı xam adla («HR_Admin») DEYİL, işçi cədvəli ilə eyni adla
    /// göstərilir — real hesabla sınaqda (2026-09-26) siyahı «HR_Admin», yanındakı cədvəl
    /// isə «HR Admini» yazırdı.
    /// </summary>
    [Fact]
    public void A_system_position_uses_the_shared_role_name()
    {
        var hrRow = new Position(
            Guid.NewGuid(), "HR_ADMIN", "HR_Admin", SystemRole.HrAdmin, isSystem: true);

        Assert.Equal(RoleDisplayName.For(SystemRole.HrAdmin), AssignablePositions.Label(hrRow));
    }

    /// <summary>Şirkətin xüsusi vəzifəsi də təklif olunur, adında pilləsi görünür.</summary>
    [Fact]
    public void A_custom_position_is_offered_with_its_tier_in_the_label()
    {
        var cashier = new Position(
            Guid.NewGuid(), "KASSIR", "Kassir", SystemRole.Seller, tenantId: Tenant, isStoreTier: true);

        var offered = AssignablePositions.For(SystemRole.StoreManager, Catalog.Append(cashier));

        var p = Assert.Single(offered, x => x.Id == cashier.Id);
        Assert.Equal($"Kassir ({RoleDisplayName.For(SystemRole.Seller)})", AssignablePositions.Label(p));
    }

    [Fact]
    public void Bulk_screen_takes_its_labels_from_the_same_source()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI")))
            dir = dir.Parent;
        Assert.NotNull(dir);

        var src = File.ReadAllText(Path.Combine(dir!.FullName, "src", "KompasOS.UI", "ViewModels", "Employees", "BulkOperationsViewModel.cs"));
        Assert.Contains("AssignablePositions.Label(", src, StringComparison.Ordinal);
    }
}
