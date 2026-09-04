using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.UI.Services;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Y-21 — AKTOR KONTEKSTİNİN kilidsiz oxunması.
///
/// <para>
/// <b>Nə baş verirdi.</b> <c>SetAuthenticatedActor</c> və <c>SignOut</c> dörd sahəni
/// <c>lock</c> altında BİRLİKDƏ dəyişirdi, lakin <c>IsAuthenticated</c>, <c>CurrentScope</c>,
/// <c>ActorId</c>, <c>ActorRole</c> kilidsiz avtomatik xassələr idi. Oxuyan tərəf onları
/// AYRI-AYRI götürəndə iki oxunuşun arasına <c>SignOut()</c> düşə bilirdi.
/// </para>
///
/// <para>
/// <b>Nəticə (real yol).</b> <c>CurrentActorAmbientTenantContext.Current</c> arxa fon
/// <c>EvidenceUploadDrainService</c> sapından çağırılır və məhz İKİ AYRI oxunuş edirdi:
/// əvvəl <c>IsAuthenticated</c>, sonra <c>CurrentScope</c>. Aralıqda <c>SignOut</c> işə
/// düşsəydi, «login var» cavabı ilə birlikdə <b>fantom</b> tenant qayıdırdı — yəni heç bir
/// şirkətə aid olmayan GUID üçün DriveScope qurulur və keşdə əbədi qalırdı (açıq SQLite
/// bağlantısı ilə). Sübut şəkli SƏHV hesaba yüklənərdi.
/// </para>
///
/// <para>
/// <b>Test necə işləyir.</b> Bir sap <c>login(A)</c> ↔ <c>SignOut()</c> arasında gedib-gəlir,
/// digəri isə adapteri oxuyur. İnvariant sadədir: adapter tenant QAYTARIRSA, o tenant məhz
/// A olmalıdır. <c>SignOut</c>-un qoyduğu placeholder scope-un ID-si TƏSADÜFİdir, ona görə
/// fantom dəyər dərhal tanınır.
/// </para>
/// </summary>
public class ActorSnapshotAtomicityTests
{
    private static readonly Guid RealTenant = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task Ambient_tenant_never_reports_a_phantom_tenant_while_signing_out()
    {
        var actor = new CurrentActorContext();
        var ambient = new CurrentActorAmbientTenantContext(actor);
        var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        Guid? phantom = null;

        var flipper = Task.Run(() =>
        {
            var actorId = Guid.NewGuid();
            var scope = TenantScope.Create(RealTenant);
            var storeScope = StoreScope.AllStores(scope);
            while (!stop.IsCancellationRequested)
            {
                actor.SetAuthenticatedActor(actorId, SystemRole.HrAdmin, scope, storeScope);
                actor.SignOut();
            }
        });

        var reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                var current = ambient.Current;
                if (current is null) continue;
                if (current.TenantId != RealTenant)
                {
                    phantom = current.TenantId;
                    return;
                }
            }
        });

        await Task.WhenAll(flipper, reader);

        Assert.True(
            phantom is null,
            $"Adapter mövcud olmayan tenant qaytardı ({phantom}) — «login var» oxunuşu ilə " +
            "scope oxunuşu ayrı anlara aid olub (Y-21).");
    }

    /// <summary>
    /// Surətin ÖZ daxili uyğunluğu: login yoxdursa scope da təmizlənmiş olmalıdır və əksinə.
    /// Sahələri bir-bir oxuyan kod bu invarianti POZA bilər, surət isə poza bilməz.
    /// </summary>
    [Fact]
    public async Task Snapshot_fields_always_belong_to_the_same_moment()
    {
        var actor = new CurrentActorContext();
        var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var actorId = Guid.NewGuid();
        string? violation = null;

        var flipper = Task.Run(() =>
        {
            var scope = TenantScope.Create(RealTenant);
            var storeScope = StoreScope.AllStores(scope);
            while (!stop.IsCancellationRequested)
            {
                actor.SetAuthenticatedActor(actorId, SystemRole.Ceo, scope, storeScope);
                actor.SignOut();
            }
        });

        var reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                var s = actor.Snapshot;
                if (s.IsAuthenticated && (s.ActorId != actorId || s.Scope.TenantId != RealTenant))
                {
                    violation = $"IsAuthenticated=true, lakin ActorId={s.ActorId}, tenant={s.Scope.TenantId}";
                    return;
                }
                if (!s.IsAuthenticated && s.ActorId != Guid.Empty)
                {
                    violation = $"IsAuthenticated=false, lakin ActorId={s.ActorId} qalıb";
                    return;
                }
            }
        });

        await Task.WhenAll(flipper, reader);

        Assert.True(violation is null, $"Surət yarımçıq vəziyyət göstərdi: {violation}");
    }

    /// <summary>
    /// Bu gün əlavə olunmuş <c>ActingScope</c>/<c>SetActingTenant</c> semantikası
    /// pozulmamalıdır: vendor Root sessiyasında başlıqdan seçilən şirkət
    /// <c>ActingScope</c>-a düşür, <c>CurrentScope</c> isə Root qalır.
    /// </summary>
    [Fact]
    public void Acting_tenant_selection_still_works_after_the_locking_change()
    {
        var actor = new CurrentActorContext();
        actor.SetAuthenticatedActor(
            Guid.NewGuid(), SystemRole.Root, TenantScope.Root, StoreScope.AllStores(TenantScope.Root));

        Assert.True(actor.CurrentScope.IsRoot);
        Assert.True(actor.ActingScope.IsRoot);
        Assert.True(actor.Snapshot.ActingScope.IsRoot);

        actor.SetActingTenant(RealTenant);

        Assert.True(actor.CurrentScope.IsRoot);
        Assert.Equal(RealTenant, actor.ActingScope.TenantId);
        Assert.Equal(RealTenant, actor.Snapshot.ActingScope.TenantId);

        // Seçim ləğv olunur.
        actor.SetActingTenant(null);
        Assert.True(actor.ActingScope.IsRoot);
    }

    /// <summary>Adi (Root olmayan) sessiya öz şirkətindən kənara çıxa bilməz.</summary>
    [Fact]
    public void A_tenant_session_cannot_switch_company()
    {
        var actor = new CurrentActorContext();
        var scope = TenantScope.Create(RealTenant);
        actor.SetAuthenticatedActor(Guid.NewGuid(), SystemRole.HrAdmin, scope, StoreScope.AllStores(scope));

        Assert.Throws<InvalidOperationException>(() => actor.SetActingTenant(Guid.NewGuid()));
        Assert.Equal(RealTenant, actor.ActingScope.TenantId);
    }

    /// <summary>Yeni login əvvəlki sessiyanın şirkət seçimini MİRAS ALMIR.</summary>
    [Fact]
    public void A_new_login_clears_the_previous_company_selection()
    {
        var actor = new CurrentActorContext();
        actor.SetAuthenticatedActor(
            Guid.NewGuid(), SystemRole.Root, TenantScope.Root, StoreScope.AllStores(TenantScope.Root));
        actor.SetActingTenant(RealTenant);
        Assert.Equal(RealTenant, actor.ActingScope.TenantId);

        actor.SetAuthenticatedActor(
            Guid.NewGuid(), SystemRole.Root, TenantScope.Root, StoreScope.AllStores(TenantScope.Root));

        Assert.True(actor.ActingScope.IsRoot);
    }
}
