using System;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Core.Domain.Auth;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// STRUKTUR QAPISI — qeydiyyatdan keçən HƏR marşrut ya menyudan əlçatan olmalıdır, ya da
/// «qəsdən gizli» siyahısında SƏBƏBİ ilə yazılmalıdır.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>attendance-approval</c> (səhər check-in təsdiq növbəsi) marşrutu
/// qeydiyyatdan keçmişdi, ekranı, ViewModel-i və use-case-i tam yazılmışdı, DI-da idi —
/// LAKİN heç bir menyuda yox idi və heç bir kod ona keçid etmirdi. Yəni kamera operatoru
/// gündəlik işinin bir addımını proqramın İÇİNDƏN aça bilmirdi; ekran yalnız skrinşot
/// alətinin siyahısında yaşayırdı.
/// </para>
/// <para>
/// <b>Niyə TEST:</b> bu qüsur heç bir xəta vermir — nə build, nə runtime. O, yalnız «niyə
/// bu ekranı tapa bilmirəm?» sualı ilə, aylar sonra üzə çıxır. Ekran yazmaq ilə onu
/// əlçatan etmək arasındakı boşluğu yalnız avtomatik yoxlama bağlaya bilər.
/// </para>
/// </summary>
public class EveryRouteIsReachableTests
{
    /// <summary>
    /// QƏSDƏN menyusuz marşrutlar. Hər sətirdə SƏBƏB var — səbəbsiz əlavə etmək bu testi
    /// mənasızlaşdırardı.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> IntentionallyHidden =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["login"] = "Autentifikasiyadan ƏVVƏL — menyu hələ mövcud deyil.",
            ["recovery"] = "Ctrl+Shift+K qısayolu ilə açılır (MainWindow KeyBinding) — menyuda olması bərpa rejimini adi funksiya kimi göstərərdi.",
            ["onboarding"] = "İlk quraşdırma sihirbazı — yalnız config yoxdursa açılır.",
            ["license-blocked"] = "Lisenziya qapısı avtomatik yönləndirir; menyudan açılan 'bloklandı' ekranı mənasızdır.",
            ["camera-picker"] = "Kiosk axınının içindən modal kimi açılır.",
            ["branch-chat"] = "Sağ-aşağı söhbət düyməsindən «Tam ekranda aç» ilə açılır — menyu bölməsi sahibin qərarı ilə silindi (2026-09-27).",
        };

    /// <summary>
    /// Menyuda görünə bilən BÜTÜN marşrutlar — hər icazə flag-i verilmiş aktor üçün.
    /// <para>
    /// Menyu rola/icazəyə görə qurulduğu üçün tək bir aktorla tam siyahı alınmır; ona görə
    /// aktor BÜTÜN icazələri daşıyır və nəticə «ümumiyyətlə əlçatandırmı» sualına cavab verir.
    /// </para>
    /// </summary>
    private static HashSet<string> MenuRoutes()
    {
        var routes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        Sta.Run(() =>
        {
            var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
            var actor = new CurrentActorContext();
            var snackbar = new MaterialDesignThemes.Wpf.SnackbarMessageQueue(TimeSpan.FromSeconds(1));

            Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions
                .AddSingleton<ICurrentActorContext>(services, actor);
            Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions
                .AddSingleton(services, actor);
            Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions
                .AddSingleton(services, snackbar);
            Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions
                .AddSingleton<NavigationService>(services);
            Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions
                .AddSingleton<INavigationService>(services, sp =>
                    Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
                        .GetRequiredService<NavigationService>(sp));
            Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions
                .AddSingleton<ShellViewModel>(services);

            var sp = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions
                .BuildServiceProvider(services);

#pragma warning disable CS0618 // test scope-u
            var scope = TenantScope.ForTests(Guid.NewGuid());
            // Root REAL girişdə həmişə bütün filialları görür (`StoreScope.ForRole`). Əvvəl burada
            // süni tək filial verilirdi — yalnız şəbəkə əhatəli aktora açılan ekran (məs. «Müqayisə»)
            // «heç bir menyuda yoxdur» kimi görünərdi.
            actor.SetAuthenticatedActor(Guid.NewGuid(), SystemRole.Root, scope,
                StoreScope.ForRole(scope, SystemRole.Root, homeStoreId: null, assignedStoreIds: null)!);
#pragma warning restore CS0618

            // BÜTÜN icazələr verilir. Sual «bir adam hamısını daşıya bilərmi» DEYİL
            // (anti-fraud buna icazə vermir), «bu ekran ÜMUMİYYƏTLƏ kiminsə menyusunda
            // görünürmü» sualıdır.
            actor.SetOverrides(
                Enum.GetValues<Permission>().ToHashSet(),
                new HashSet<Permission>());

            var shell = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
                .GetRequiredService<ShellViewModel>(sp);

            foreach (var item in shell.NavItems)
            {
                // Başlıq sətirlərinin route-u boşdur.
                if (!string.IsNullOrWhiteSpace(item.Route)) routes.Add(item.Route);
            }
        });

        return routes;
    }

    [Fact]
    public void Every_registered_route_is_reachable_from_a_menu()
    {
        var registered = ProductionRoutePolicies.All
            .Select(r => r.Route)
            .ToList();

        Assert.NotEmpty(registered);

        var menu = MenuRoutes();

        var orphans = registered
            .Where(r => !menu.Contains(r) && !IntentionallyHidden.ContainsKey(r))
            .OrderBy(r => r, StringComparer.Ordinal)
            .ToList();

        Assert.True(orphans.Count == 0,
            "Bu marşrutlar qeydiyyatdadır, lakin HEÇ BİR menyudan açılmır — istifadəçi " +
            "ekranı tapa bilməyəcək:" + Environment.NewLine +
            string.Join(Environment.NewLine, orphans) + Environment.NewLine +
            "Ya `ShellViewModel`-ə menyu elementi əlavə et, ya da `IntentionallyHidden`-ə " +
            "SƏBƏBİ ilə yaz.");
    }

    /// <summary>
    /// TƏRS istiqamət: menyuda olan, lakin qeydiyyatdan keçməyən marşrut — kliklə çökən
    /// və ya heç nə etməyən düymədir.
    /// </summary>
    [Fact]
    public void Every_menu_item_points_at_a_registered_route()
    {
        var registered = ProductionRoutePolicies.All
            .Select(r => r.Route)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var broken = MenuRoutes()
            .Where(r => !registered.Contains(r))
            .OrderBy(r => r, StringComparer.Ordinal)
            .ToList();

        Assert.True(broken.Count == 0,
            "Menyuda qeydiyyatdan keçməyən marşrut var — klik heç nə etməyəcək:" +
            Environment.NewLine + string.Join(Environment.NewLine, broken));
    }

    /// <summary>«Qəsdən gizli» siyahısında KÖHNƏLMİŞ (artıq mövcud olmayan) marşrut qalmamalıdır.</summary>
    [Fact]
    public void The_hidden_list_has_no_stale_entries()
    {
        var registered = ProductionRoutePolicies.All
            .Select(r => r.Route)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var stale = IntentionallyHidden.Keys
            .Where(k => !registered.Contains(k))
            .ToList();

        Assert.True(stale.Count == 0,
            "«Qəsdən gizli» siyahısında artıq qeydiyyatda olmayan marşrut var: " +
            string.Join(", ", stale));
    }
}
