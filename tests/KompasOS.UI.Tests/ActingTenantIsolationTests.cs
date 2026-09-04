using System;
using KompasOS.Core.Domain.Auth;
using KompasOS.UI.Services;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// TENANT İZOLYASİYASI — başlıqdakı şirkət seçicisinin təhlükəsizlik müqaviləsi.
///
/// <para>
/// Vendor bir PC-dən bir neçə müştəri şirkəti idarə edir. «Hansı şirkətlə işləyirəm»
/// seçimi sessiya vəziyyətidir və SIZMA nöqtəsidir: seçim bir sessiyadan digərinə
/// keçsəydi, növbəti istifadəçi hesabatı bilmədən BAŞQA şirkətin kontekstində açardı.
/// Buradakı testlər həmin qaydaları kilidləyir — görünüş deyil, DAVRANIŞ yoxlanılır.
/// </para>
/// </summary>
public class ActingTenantIsolationTests
{
    private static readonly Guid CompanyA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CompanyB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ActorId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    /// <summary>Vendor Root sessiyası — cross-tenant scope, şirkət hələ seçilməyib.</summary>
    private static CurrentActorContext RootSession()
    {
        var ctx = new CurrentActorContext();
        ctx.SetAuthenticatedActor(
            ActorId, SystemRole.Root, TenantScope.Root, StoreScope.AllStores(TenantScope.Root));
        return ctx;
    }

    /// <summary>Adi (tenant) sessiya — konkret şirkətə bağlı istifadəçi.</summary>
    private static CurrentActorContext TenantSession(Guid tenantId, SystemRole role = SystemRole.HrAdmin)
    {
        var ctx = new CurrentActorContext();
        var scope = TenantScope.Create(tenantId);
        ctx.SetAuthenticatedActor(ActorId, role, scope, StoreScope.AllStores(scope));
        return ctx;
    }

    // ─────────────────────────── ƏSAS QAYDA ───────────────────────────

    /// <summary>
    /// Adi istifadəçi öz şirkətindən KƏNARA çıxa bilməz. Bu, seçicinin gizlədilməsindən
    /// asılı olmamalıdır: UI-nin gizlətməsi vizual qərardır, bu isə struktur qadağadır.
    /// </summary>
    [Theory]
    [InlineData(SystemRole.Ceo)]
    [InlineData(SystemRole.Admin)]
    [InlineData(SystemRole.HrAdmin)]
    [InlineData(SystemRole.StoreManager)]
    [InlineData(SystemRole.CameraOperator)]
    [InlineData(SystemRole.Seller)]
    public void SetActingTenant_OnTenantSession_Throws(SystemRole role)
    {
        var ctx = TenantSession(CompanyA, role);

        var ex = Assert.Throws<InvalidOperationException>(() => ctx.SetActingTenant(CompanyB));
        Assert.Contains("Root", ex.Message, StringComparison.OrdinalIgnoreCase);

        // Ən vacibi: cəhddən SONRA da scope dəyişməyib.
        Assert.Equal(CompanyA, ctx.ActingScope.TenantId);
    }

    /// <summary>Adi sessiyada `ActingScope` sadəcə `CurrentScope`-dur — əlavə davranış yoxdur.</summary>
    [Fact]
    public void ActingScope_MirrorsCurrentScope_OnTenantSession()
    {
        var ctx = TenantSession(CompanyA);

        Assert.False(ctx.ActingScope.IsRoot);
        Assert.Equal(ctx.CurrentScope.TenantId, ctx.ActingScope.TenantId);
    }

    /// <summary>
    /// Root sessiyada şirkət seçilməyibsə `ActingScope` ROOT qalır — sükutla hansısa
    /// şirkətə düşmür. Ekranlar bunu görüb öz fail-closed mesajını göstərir.
    /// </summary>
    [Fact]
    public void ActingScope_IsRoot_WhenNoCompanyChosen()
    {
        var ctx = RootSession();

        Assert.True(ctx.ActingScope.IsRoot);
    }

    [Fact]
    public void SetActingTenant_OnRootSession_SwitchesActingScopeOnly()
    {
        var ctx = RootSession();

        ctx.SetActingTenant(CompanyA);

        Assert.Equal(CompanyA, ctx.ActingScope.TenantId);
        Assert.False(ctx.ActingScope.IsRoot);
        // `CurrentScope` TOXUNULMUR: Root Control, bərpa və vendor telemetriyası
        // həqiqətən cross-tenant-dır və onların scope-u dəyişməməlidir.
        Assert.True(ctx.CurrentScope.IsRoot);
    }

    [Fact]
    public void SetActingTenant_Null_CancelsSelection()
    {
        var ctx = RootSession();
        ctx.SetActingTenant(CompanyA);

        ctx.SetActingTenant(null);

        Assert.True(ctx.ActingScope.IsRoot);
    }

    /// <summary>Boş GUID şirkət deyil — «ləğv et» üçün açıq şəkildə `null` ötürülməlidir.</summary>
    [Fact]
    public void SetActingTenant_EmptyGuid_Throws()
    {
        var ctx = RootSession();

        Assert.Throws<ArgumentException>(() => ctx.SetActingTenant(Guid.Empty));
        Assert.True(ctx.ActingScope.IsRoot);
    }

    // ─────────────────── SESSİYA SƏRHƏDLƏRİ (sızma qapıları) ───────────────────

    /// <summary>
    /// YENİ LOGIN əvvəlki sessiyanın şirkət seçimini MİRAS ALMAMALIDIR.
    /// Sabotaj ssenarisi: vendor A şirkətini seçir, çıxmadan başqa hesabla daxil olur —
    /// yeni sessiya A-nın kontekstində açılsaydı, istifadəçi bunu bilmədən yad şirkətin
    /// sənədlərini görərdi.
    /// </summary>
    [Fact]
    public void Login_ClearsCompanySelectionFromPreviousSession()
    {
        var ctx = RootSession();
        ctx.SetActingTenant(CompanyA);
        Assert.Equal(CompanyA, ctx.ActingScope.TenantId);

        // Yeni login (yenə Root — ən çətin hal: scope tipi dəyişmir, yəni seçim
        // «avtomatik» sıfırlanmır, məhz kod onu təmizləməlidir).
        ctx.SetAuthenticatedActor(
            ActorId, SystemRole.Root, TenantScope.Root, StoreScope.AllStores(TenantScope.Root));

        Assert.True(ctx.ActingScope.IsRoot);
    }

    /// <summary>ÇIXIŞ şirkət seçimini təmizləyir — seçim həssas sessiya vəziyyətidir.</summary>
    [Fact]
    public void SignOut_ClearsCompanySelection()
    {
        var ctx = RootSession();
        ctx.SetActingTenant(CompanyA);

        ctx.SignOut();

        // Çıxışdan sonra yenidən Root sessiya açılır — köhnə seçim geri gəlməməlidir.
        ctx.SetAuthenticatedActor(
            ActorId, SystemRole.Root, TenantScope.Root, StoreScope.AllStores(TenantScope.Root));
        Assert.True(ctx.ActingScope.IsRoot);
    }

    /// <summary>
    /// Root sessiyadan sonra ADİ sessiya açılırsa, əvvəlki şirkət seçimi heç bir formada
    /// yeni istifadəçinin scope-una sızmamalıdır.
    /// </summary>
    [Fact]
    public void TenantLoginAfterRootSelection_UsesOwnScopeOnly()
    {
        var ctx = RootSession();
        ctx.SetActingTenant(CompanyA);

        var scope = TenantScope.Create(CompanyB);
        ctx.SetAuthenticatedActor(ActorId, SystemRole.HrAdmin, scope, StoreScope.AllStores(scope));

        Assert.Equal(CompanyB, ctx.ActingScope.TenantId);
    }

    // ─────────────────── UI YENİLƏNMƏSİ ───────────────────

    /// <summary>
    /// Seçim `AuthChanged` atəşləməlidir — açıq ekranlar bu siqnala görə yenilənir.
    /// Atəşlənməsə istifadəçi şirkəti dəyişər, ekranda isə köhnə şirkətin datası qalar.
    /// </summary>
    [Fact]
    public void SetActingTenant_RaisesAuthChanged()
    {
        var ctx = RootSession();
        var fired = 0;
        ctx.AuthChanged += (_, _) => fired++;

        ctx.SetActingTenant(CompanyA);
        Assert.Equal(1, fired);

        ctx.SetActingTenant(null);
        Assert.Equal(2, fired);
    }

    /// <summary>
    /// Rədd edilən cəhd hadisə ATƏŞLƏMƏMƏLİDİR — əks halda UI «nəsə dəyişdi» deyib
    /// yenilənər və istifadəçi əməliyyatın uğurlu olduğunu zənn edərdi.
    /// </summary>
    [Fact]
    public void RejectedSetActingTenant_DoesNotRaiseAuthChanged()
    {
        var ctx = TenantSession(CompanyA);
        var fired = 0;
        ctx.AuthChanged += (_, _) => fired++;

        Assert.Throws<InvalidOperationException>(() => ctx.SetActingTenant(CompanyB));

        Assert.Equal(0, fired);
    }
}
