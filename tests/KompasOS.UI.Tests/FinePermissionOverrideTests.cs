using System;
using KompasOS.Core.Domain.Auth;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using KompasOS.UI.ViewModels.Fines;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.UI.Tests;

/// <summary>
/// Senior review #5 reqressiyası — cərimə ekranlarının icazə qapıları.
/// <para>
/// BUG-IN ÖZÜ: hər iki ViewModel <c>PermissionCatalog.DefaultsByRole[_actor.ActorRole]</c>
/// oxuyurdu, yəni YALNIZ rol-defoltunu. Domen isə fərdi override-a üstünlük verir
/// (<c>Employee.HasPermission</c>). Nəticədə <c>can_publish_fines</c> icazəsi GERİ ALINMIŞ
/// HrAdmin-də düymə AKTİV görünürdü və klikləyəndə izahsız
/// <c>UnauthorizedAccessException</c> alınırdı ("görmək = səlahiyyət" qaydasının pozulması).
/// İndi hər ikisi <see cref="ICurrentActorContext.HasPermission"/> istifadə edir.
/// </para>
/// </summary>
public class FinePermissionOverrideTests
{
    /// <summary>Revoke edilmiş HrAdmin-də toplu nəşr qapısı BAĞLI olmalıdır.</summary>
    [Fact]
    public void FineManagement_CanPublish_Is_False_When_Permission_Revoked_By_Override()
    {
        var actor = Actor(SystemRole.HrAdmin, denied: Permission.CanPublishFines);
        var vm = BuildManagement(actor);

        // Rol-defoltu HrAdmin üçün TRUE-dur — köhnə kod məhz buna görə düyməni açıq göstərirdi.
        Assert.Contains(Permission.CanPublishFines, PermissionCatalog.DefaultsByRole[SystemRole.HrAdmin]);
        Assert.False(vm.CanPublish);
    }

    /// <summary>Override yoxdursa rol-defoltu qüvvədədir — davranış dəyişməyib.</summary>
    [Fact]
    public void FineManagement_CanPublish_Is_True_For_HrAdmin_Without_Override()
    {
        var vm = BuildManagement(Actor(SystemRole.HrAdmin));
        Assert.True(vm.CanPublish);
    }

    /// <summary>Satıcıda rol-defolt da yoxdur → bağlı (SEC-001 qorunur).</summary>
    [Fact]
    public void FineManagement_CanPublish_Is_False_For_Seller()
    {
        var vm = BuildManagement(Actor(SystemRole.Seller));
        Assert.False(vm.CanPublish);
    }

    /// <summary>
    /// Fərdi GRANT override rol-defoltunda olmayan icazəni açır — domenlə eyni semantika
    /// (bax <c>Employee.HasPermission</c>: override → rol-defolt).
    /// </summary>
    [Fact]
    public void FineManagement_CanPublish_Is_True_When_Granted_By_Override()
    {
        var vm = BuildManagement(Actor(SystemRole.Admin, granted: Permission.CanPublishFines));
        Assert.True(vm.CanPublish);
    }

    /// <summary>Tək-cərimə icmalı ekranında Təsdiq/Rədd düymələri də eyni qapıdan keçir.</summary>
    [Fact]
    public void FinesReview_Approve_And_Reject_Are_Disabled_When_Permission_Revoked()
    {
        var actor = Actor(SystemRole.HrAdmin, denied: Permission.CanPublishFines);
        var vm = BuildReview(actor);

        Assert.False(vm.ApproveCommand.CanExecute(null));
        Assert.False(vm.RejectCommand.CanExecute(null));
    }

    [Fact]
    public void FinesReview_Approve_Is_Enabled_For_HrAdmin_Without_Override()
    {
        var vm = BuildReview(Actor(SystemRole.HrAdmin));
        Assert.True(vm.ApproveCommand.CanExecute(null));
    }

    // ------- helpers -------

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

    // Repository/use case bağımlılıqları bu testlərdə İSTİFADƏ OLUNMUR — yoxlanan qapı
    // yalnız `_actor`-a baxır; ona görə null! ötürülür (ctor validasiya etmir).
    private static FineManagementViewModel BuildManagement(ICurrentActorContext actor) =>
        new(null!, null!, null!, actor, NullLogger<FineManagementViewModel>.Instance);

    // K-18: konstruktora `FineAppealUseCase` əlavə olundu — bu testlərdə İSTİFADƏ OLUNMUR
    // (yoxlanan qapı yalnız `_actor`-a baxır), ona görə digərləri kimi null! ötürülür.
    private static FinesReviewViewModel BuildReview(ICurrentActorContext actor) =>
        new(null!, null!, null!, null!, actor, NullLogger<FinesReviewViewModel>.Instance);
}
