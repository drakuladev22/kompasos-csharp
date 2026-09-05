using System;
using KompasOS.Core.Domain.Auth;
using KompasOS.UI.Services;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// SEC-008 — <see cref="CurrentActorContext"/>-in giriş ƏVVƏLİ və çıxış SONRASI tenant vəziyyəti.
///
/// <para>
/// Bu zəmanət əvvəl <c>TenantIsolationRegressionTests</c>-də boş gövdəli «Skip» marker idi
/// («UI reference yoxdur (Core.Tests)»). Doğru ünvan elə əvvəldən <c>KompasOS.UI.Tests</c>
/// idi — orada UI istinadı var — sadəcə test köçürülməmişdi.
/// </para>
///
/// <para>
/// <b>Niyə vacibdir:</b> bootstrap scope-u «sadələşdirib» <see cref="TenantScope.Root"/>
/// qoymaq çox cəlbedici görünür (kod qısalır, dev-də hər şey görünür). Nəticəsi isə budur:
/// autentifikasiyadan ƏVVƏL işə düşən hər sorğu BÜTÜN şirkətləri oxuya bilər. Təsadüfi
/// GUID isə fail-closed-dur — belə tenant yoxdur, sorğu boş qayıdır.
/// </para>
/// </summary>
public class CurrentActorContextScopeTests
{
    [Fact]
    public void A_fresh_context_is_not_authenticated_and_never_carries_the_root_scope()
    {
        var ctx = new CurrentActorContext();

        Assert.False(ctx.IsAuthenticated);
        Assert.False(ctx.CurrentScope.IsRoot);
        Assert.NotEqual(Guid.Empty, ctx.CurrentScope.TenantId);
    }

    [Fact]
    public void Sign_out_replaces_the_scope_so_the_previous_company_cannot_leak()
    {
        var ctx = new CurrentActorContext();
        var tenant = Guid.NewGuid();
        var scope = TenantScope.Create(tenant);

        ctx.SetAuthenticatedActor(Guid.NewGuid(), SystemRole.Ceo, scope, StoreScope.AllStores(scope));
        Assert.True(ctx.IsAuthenticated);
        Assert.Equal(tenant, ctx.CurrentScope.TenantId);

        ctx.SignOut();

        Assert.False(ctx.IsAuthenticated);
        // Köhnə şirkət scope-u SAXLANMIR — növbəti istifadəçi onun datasını görməməlidir.
        Assert.NotEqual(tenant, ctx.CurrentScope.TenantId);
        Assert.False(ctx.CurrentScope.IsRoot);
        // Vendor «şirkət seçimi» də təmizlənir: `ActingScope` köhnə şirkətə qayıtmır.
        Assert.NotEqual(tenant, ctx.ActingScope.TenantId);
    }

    /// <summary>
    /// Vendor Root üçün «şirkət seçimi» çıxışda TƏMİZLƏNİR. Qalsaydı, növbəti (adi)
    /// istifadəçinin sessiyası köhnə seçilmiş şirkətə baxmağa davam edərdi.
    /// </summary>
    [Fact]
    public void Sign_out_clears_the_vendor_company_selection()
    {
        var ctx = new CurrentActorContext();
        var picked = Guid.NewGuid();

        ctx.SetAuthenticatedActor(
            Guid.NewGuid(), SystemRole.Root, TenantScope.Root, StoreScope.AllStores(TenantScope.Root));
        ctx.SetActingTenant(picked);
        Assert.Equal(picked, ctx.ActingScope.TenantId);

        ctx.SignOut();

        Assert.NotEqual(picked, ctx.ActingScope.TenantId);
    }

    [Fact]
    public void Two_sign_outs_do_not_reuse_the_same_placeholder_scope()
    {
        var ctx = new CurrentActorContext();

        ctx.SignOut();
        var first = ctx.CurrentScope.TenantId;
        ctx.SignOut();

        // Hər çıxış TƏZƏ plaseholder qoyur — köhnə scope-a bağlanmış keş/abunə
        // yeni sessiyada «hələ də etibarlı» görünməsin.
        Assert.NotEqual(first, ctx.CurrentScope.TenantId);
    }
}
