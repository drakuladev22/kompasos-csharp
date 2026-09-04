using System;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Catalog;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Catalog;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.UI.Tests;

/// <summary>
/// Kataloq idarəetməsinin iki bug-ı üçün reqressiya testləri.
///
/// <para>
/// <b>BUG 1 — QİYMƏT DƏYİŞDİRİLƏ BİLMİRDİ:</b> ekranda yalnız «Əlavə et» və «Deaktiv»
/// vardı. <c>FineTypeCatalogItem.Update</c> / <c>WorkMode.Rename</c> /
/// <c>LeaveTypeCatalogItem.Update</c> domendə MÖVCUD idi, lakin SIFIR çağırışçısı vardı —
/// mövcud cərimə növünün qiymətini dəyişmək üçün yeganə yol köhnəni deaktiv edib eyni
/// adla yenisini yaratmaq idi (kataloqda dublikat, hesabatda iki ayrı sətir).
/// </para>
///
/// <para>
/// <b>BUG 2 — İCAZƏ YOXLAMASI FƏRDİ OVERRIDE-I GÖRMÜRDÜ:</b>
/// <c>PermissionCatalog.DefaultsByRole[_actor.ActorRole].Contains(p)</c> yalnız
/// rol-defoltuna baxırdı — <see cref="FinePermissionOverrideTests"/>-dəki ilə EYNİ
/// bug sinfi, sadəcə bu ekranda düzəldilməmiş qalmışdı.
/// </para>
/// </summary>
public class CatalogEditingTests
{
    // ── BUG 1: mövcud sətrin redaktəsi ──────────────────────────────────────

    [Fact]
    public void FineType_Row_Begins_Edit_With_The_Current_Values()
    {
        var row = new FineTypeRowViewModel(FineType("5 dəq. gecikmə", 5.00m));

        Assert.False(row.IsEditing);
        row.BeginEdit();

        Assert.True(row.IsEditing);
        Assert.Equal("5 dəq. gecikmə", row.EditName);
        // «5.00» olmalıdır, «5.00 AZN» YOX — sonuncu yadda saxlayanda parse-ı sındırardı.
        Assert.Equal("5.00", row.EditAmountText);
    }

    [Fact]
    public void FineType_Apply_Changes_The_Underlying_Price()
    {
        var row = new FineTypeRowViewModel(FineType("5 dəq. gecikmə", 5.00m));

        row.Apply("5 dəq. gecikmə", new Money(8.50m));

        Assert.Equal(new Money(8.50m), row.Model.StandardAmount);
        Assert.Equal(new Money(8.50m), row.Amount);
        Assert.Contains("8.50", row.AmountText);
    }

    [Fact]
    public void FineType_Cancel_Leaves_The_Model_Untouched()
    {
        var row = new FineTypeRowViewModel(FineType("Ad", 5.00m));

        row.BeginEdit();
        row.EditName = "Başqa ad";
        row.EditAmountText = "999.00";
        row.EndEdit();   // «Ləğv et»

        Assert.False(row.IsEditing);
        Assert.Equal("Ad", row.Model.Name);
        Assert.Equal(new Money(5.00m), row.Model.StandardAmount);
    }

    [Fact]
    public void FineType_Apply_Rejects_A_Negative_Price()
    {
        var row = new FineTypeRowViewModel(FineType("Ad", 5.00m));
        Assert.Throws<ArgumentException>(() => row.Apply("Ad", new Money(-1m)));
    }

    [Fact]
    public void FineType_Apply_Rejects_An_Empty_Name()
    {
        var row = new FineTypeRowViewModel(FineType("Ad", 5.00m));
        Assert.Throws<ArgumentException>(() => row.Apply("   ", new Money(5m)));
    }

    [Fact]
    public void WorkMode_And_LeaveType_Rows_Are_Editable_Too()
    {
        var wm = new WorkModeRowViewModel(new WorkMode(Guid.NewGuid(), Guid.NewGuid(), "Növbə A", "09:00–18:00"));
        wm.Apply("Növbə B", "10:00–19:00");
        Assert.Equal("Növbə B", wm.Model.Name);
        Assert.Equal("10:00–19:00", wm.Model.ScheduleLabel);

        var lt = new LeaveTypeRowViewModel(new LeaveTypeCatalogItem(Guid.NewGuid(), Guid.NewGuid(), "Nahar", 60));
        lt.Apply("Nahar fasiləsi", 45);
        Assert.Equal("Nahar fasiləsi", lt.Model.Name);
        Assert.Equal(45, lt.Model.DefaultDurationMinutes);
    }

    // ── BUG 2: icazə qapısı fərdi override-ı nəzərə alır ────────────────────

    [Fact]
    public void CanEditFineTypes_Is_False_When_Permission_Revoked_By_Override()
    {
        var actor = Actor(SystemRole.Ceo, denied: Permission.CanManageFineTypes);
        var vm = Build(actor);

        // Rol-defoltu CEO üçün TRUE-dur — köhnə kod məhz buna görə tab-ı açıq göstərirdi.
        Assert.Contains(Permission.CanManageFineTypes, PermissionCatalog.DefaultsByRole[SystemRole.Ceo]);
        Assert.False(vm.CanEditFineTypes);
    }

    [Fact]
    public void CanEditFineTypes_Is_True_When_Granted_By_Override()
    {
        var vm = Build(Actor(SystemRole.HrAdmin, granted: Permission.CanManageFineTypes));
        Assert.True(vm.CanEditFineTypes);
    }

    [Fact]
    public void CanEditFineTypes_Falls_Back_To_The_Role_Default_Without_Overrides()
    {
        Assert.True(Build(Actor(SystemRole.Ceo)).CanEditFineTypes);
        Assert.False(Build(Actor(SystemRole.Seller)).CanEditFineTypes);
    }

    [Fact]
    public void Scope_Tenant_Comes_From_The_Logged_In_Actor_Not_Guid_Empty()
    {
        // Əvvəl sabit `Guid.Empty` idi — çox-tenant quraşdırmada bir şirkətin cərimə
        // növü digərində görünürdü.
        var actor = Actor(SystemRole.Ceo);
        var vm = Build(actor);

        Assert.NotEqual(Guid.Empty, vm.ScopeTenantId);
        Assert.Equal(actor.CurrentScope.TenantId, vm.ScopeTenantId);
    }

    // ── köməkçilər ──────────────────────────────────────────────────────────

    private static FineTypeCatalogItem FineType(string name, decimal amount)
        => new(Guid.NewGuid(), Guid.NewGuid(), name, new Money(amount));

    private static CurrentActorContext Actor(
        SystemRole role, Permission? granted = null, Permission? denied = null)
    {
        var actor = new CurrentActorContext();
        actor.SetAuthenticatedActor(Guid.NewGuid(), role, actor.CurrentScope, actor.CurrentStoreScope);
        actor.SetOverrides(
            granted is Permission g ? new HashSet<Permission> { g } : new HashSet<Permission>(),
            denied is Permission d ? new HashSet<Permission> { d } : new HashSet<Permission>());
        return actor;
    }

    // Use case bağımlılığı bu testlərdə İSTİFADƏ OLUNMUR — yoxlanan qapı yalnız
    // `_actor`-a baxır (FinePermissionOverrideTests ilə eyni naxış).
    private static CatalogManagementViewModel Build(ICurrentActorContext actor) =>
        new(null!, actor, NullLogger<CatalogManagementViewModel>.Instance);
}
