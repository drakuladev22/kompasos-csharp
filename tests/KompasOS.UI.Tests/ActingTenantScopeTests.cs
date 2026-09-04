using System;
using KompasOS.Core.Domain.Auth;
using KompasOS.UI.Services;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Vendor Root sessiyasının «hansı şirkətlə işləyirəm» konteksti (<c>ActingScope</c>).
///
/// <para>
/// <b>Niyə iki ayrı scope var:</b> vendor bir PC-dən bir neçə müştəri şirkəti idarə edir.
/// Aylıq hesabat, elanlar, vəzifələr, tapşırıqlar — hamısı BİR şirkətin sənədidir və Root
/// scope ilə sorğu qadağandır (cross-tenant sətirlərin bir faylda qarışması məlumat
/// sızmasıdır). Əvvəl bu ekranlar Root sessiyada sadəcə dayanırdı. <c>CurrentScope</c>-u
/// üzərindən yazmaq isə Root Control, bərpa və vendor telemetriyasını — yəni HƏQİQƏTƏN
/// cross-tenant olanları — sındırardı.
/// </para>
///
/// <para>
/// Aşağıdakı qaydaların hər biri tenant izolyasiyasına aiddir və pozulması SƏSSİZ olardı:
/// istifadəçi ekranda düzgün görünən data görər, amma o data BAŞQA şirkətinki olar.
/// </para>
/// </summary>
public class ActingTenantScopeTests
{
    private static readonly Guid CompanyA = Guid.Parse("aaaaaaaa-1111-1111-1111-111111111111");
    private static readonly Guid CompanyB = Guid.Parse("bbbbbbbb-2222-2222-2222-222222222222");

    /// <summary>Adi (tenant) sessiyada iki scope EYNİ olmalıdır — heç bir seçim yoxdur.</summary>
    [Fact]
    public void For_a_tenant_session_the_acting_scope_is_just_the_current_scope()
    {
        var actor = AuthenticateAs(SystemRole.HrAdmin, CompanyA);

        Assert.False(actor.ActingScope.IsRoot);
        Assert.Equal(actor.CurrentScope.TenantId, actor.ActingScope.TenantId);
    }

    /// <summary>
    /// Root sessiyada şirkət SEÇİLƏNƏ QƏDƏR <c>ActingScope</c> Root qalır. Bu qəsdəndir:
    /// ekranlar «şirkət seçin» deyə bilsin. Təxmini şirkət seçilsəydi (məsələn siyahının
    /// birincisi), vendor bilmədən BAŞQA şirkətin hesabatını çıxara bilərdi.
    /// </summary>
    [Fact]
    public void A_root_session_starts_with_no_company_selected()
    {
        var actor = AuthenticateAsRoot();

        Assert.True(actor.ActingScope.IsRoot);
    }

    [Fact]
    public void Selecting_a_company_switches_only_the_acting_scope()
    {
        var actor = AuthenticateAsRoot();

        actor.SetActingTenant(CompanyA);

        Assert.False(actor.ActingScope.IsRoot);
        Assert.Equal(CompanyA, actor.ActingScope.TenantId);

        // `CurrentScope` TOXUNULMAZ qalır — Root Control və bərpa ekranları ona söykənir.
        Assert.True(actor.CurrentScope.IsRoot);
    }

    [Fact]
    public void Clearing_the_selection_returns_to_the_root_scope()
    {
        var actor = AuthenticateAsRoot();
        actor.SetActingTenant(CompanyA);

        actor.SetActingTenant(null);

        Assert.True(actor.ActingScope.IsRoot);
    }

    /// <summary>
    /// <b>Adi istifadəçi öz şirkətindən kənara çıxa BİLMƏZ.</b> Bu, tenant izolyasiyasının
    /// birbaşa qaydasıdır: metod sükutla nəzərə alınmasa, çağıran «keçid oldu» sanardı.
    /// </summary>
    [Fact]
    public void A_tenant_user_cannot_switch_companies()
    {
        var actor = AuthenticateAs(SystemRole.Ceo, CompanyA);

        var ex = Assert.Throws<InvalidOperationException>(() => actor.SetActingTenant(CompanyB));

        Assert.Contains("Root", ex.Message);
        Assert.Equal(CompanyA, actor.ActingScope.TenantId);
    }

    /// <summary>
    /// <b>Yeni login əvvəlki seçimi MİRAS ALMAMALIDIR.</b> Vendor A şirkətini seçib çıxsa,
    /// növbəti istifadəçi bilmədən həmin şirkətin kontekstində işləyərdi.
    /// </summary>
    [Fact]
    public void A_new_login_never_inherits_the_previous_company_selection()
    {
        var actor = AuthenticateAsRoot();
        actor.SetActingTenant(CompanyA);

        // İkinci login — yenə Root, amma yeni sessiya.
        AuthenticateRootOn(actor);

        Assert.True(actor.ActingScope.IsRoot);
    }

    [Fact]
    public void Signing_out_clears_the_company_selection()
    {
        var actor = AuthenticateAsRoot();
        actor.SetActingTenant(CompanyA);

        actor.SignOut();
        AuthenticateRootOn(actor);

        Assert.True(actor.ActingScope.IsRoot);
    }

    /// <summary>Seçim dəyişəndə açıq ekranlar xəbər tutmalıdır, yoxsa köhnə data qalar.</summary>
    [Fact]
    public void Changing_the_company_raises_the_auth_changed_event()
    {
        var actor = AuthenticateAsRoot();
        var fired = 0;
        actor.AuthChanged += (_, _) => fired++;

        actor.SetActingTenant(CompanyA);

        Assert.Equal(1, fired);
    }

    /// <summary>Boş GUID şirkət deyil — seçimi ləğv etmək üçün ayrıca `null` var.</summary>
    [Fact]
    public void An_empty_guid_is_rejected_rather_than_treated_as_a_company()
    {
        var actor = AuthenticateAsRoot();

        Assert.Throws<ArgumentException>(() => actor.SetActingTenant(Guid.Empty));
    }

    // ------- helpers -------

    private static CurrentActorContext AuthenticateAsRoot()
    {
        var actor = new CurrentActorContext();
        AuthenticateRootOn(actor);
        return actor;
    }

    private static void AuthenticateRootOn(CurrentActorContext actor)
    {
#pragma warning disable CS0618 // test scope-u
        actor.SetAuthenticatedActor(
            Guid.NewGuid(), SystemRole.Root, TenantScope.Root, StoreScope.AllStores(TenantScope.Root));
#pragma warning restore CS0618
    }

    private static CurrentActorContext AuthenticateAs(SystemRole role, Guid tenantId)
    {
        var actor = new CurrentActorContext();
#pragma warning disable CS0618 // test scope-u
        var scope = TenantScope.ForTests(tenantId);
        actor.SetAuthenticatedActor(Guid.NewGuid(), role, scope, StoreScope.AllStores(scope));
#pragma warning restore CS0618
        return actor;
    }
}
