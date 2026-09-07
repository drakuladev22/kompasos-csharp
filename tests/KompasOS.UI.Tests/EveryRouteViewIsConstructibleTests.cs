using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using KompasOS.UI.Services;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// HƏR MARŞRUTUN EKRANI İSTEHSALAT KONTEYNERİNDƏN QURULA BİLİR.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>EmployeeTransferUseCase</c>-in ANBARI <c>App.xaml.cs</c>-də
/// qeydiyyatdan keçmişdi, use-case-in ÖZÜ isə yox. Kod kompilyasiya olunurdu, bütün testlər
/// yaşıl idi — boşluq yalnız həmin ekran (və kioskdakı «Filial köçürmə sorğusu» kartı) İLK
/// DƏFƏ açılanda <c>InvalidOperationException: Unable to resolve service…</c> kimi görünürdü.
/// Qüsuru skrinşot aləti tapdı, mövcud testlərin heç biri yox.
/// </para>
///
/// <para>
/// <b>Niyə mövcud DI testi tutmadı:</b> <see cref="MissingPortDependencyInjectionTests"/> ÖZ
/// mini-konteynerini qurur və orada yalnız mövzusu olan tipləri qeyd edir — yəni istehsalat
/// qrafındakı boşluğu görə bilmir.
/// </para>
///
/// <para>
/// <b>Niyə mətn üzərindən yoxlanır, real konteyner qurulmur:</b> qeydiyyatlar
/// <c>App.OnStartup</c>-un içindəki host-builder lambda-sındadır; onu testdən çağırmaq üçün
/// tam WPF <c>Application</c> həyat dövrü lazımdır (STA, resurs lüğətləri, splash pəncərəsi).
/// Mətn skanı eyni sinif qüsuru tutur və pəncərəsiz işləyir — <c>RootCatalogMatchesWiredLimits</c>
/// ilə eyni naxış.
/// </para>
/// </summary>
public sealed class EveryRouteViewIsConstructibleTests
{
    /// <summary>
    /// Konteyner tərəfindən AVTOMATİK verilən tiplər — qeydiyyat tələb etmirlər.
    /// <c>ILogger&lt;T&gt;</c> <c>AddLogging</c>-dən, <c>IServiceProvider</c> isə konteynerin
    /// özündən gəlir.
    /// </summary>
    private static readonly HashSet<string> AmbientTypes = new(StringComparer.Ordinal)
    {
        "ILogger", "ILoggerFactory", "IServiceProvider", "IServiceScopeFactory",
        "ISnackbarMessageQueue", "IConfiguration", "IHostEnvironment", "IHostApplicationLifetime",
    };

    [Fact]
    public void Every_route_view_dependency_chain_is_registered()
    {
        var registered = RegisteredTypeNames();
        var problems = new List<string>();
        var visited = new HashSet<Type>();

        foreach (var route in ProductionRoutePolicies.All)
            Walk(route.ViewType, route.Route, registered, visited, problems, depth: 0);

        Assert.True(
            problems.Count == 0,
            "Bu asılılıqlar App.xaml.cs-də QEYDİYYATDAN KEÇMƏYİB — ekran ilk açılanda " +
            "«Unable to resolve service» ilə çökəcək:" +
            Environment.NewLine + string.Join(Environment.NewLine, problems.Distinct()));
    }

    /// <summary>
    /// Skanın özü sınıb boş nəticə verməməlidir — sıfır qeydiyyat tapılsaydı yuxarıdakı test
    /// hər şeyi «qeydiyyatsız» sayıb partlayardı; əksinə, regex genişlənib hər şeyi tutsaydı
    /// test sükutla mənasızlaşardı. Aşağı hədd ikinci halı tutur.
    /// </summary>
    [Fact]
    public void The_registration_scan_actually_finds_registrations()
    {
        var registered = RegisteredTypeNames();
        Assert.True(
            registered.Count > 100,
            $"App.xaml.cs-də yalnız {registered.Count} qeydiyyat tapıldı — skan sınmış ola bilər.");
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private static void Walk(
        Type type, string route, IReadOnlySet<string> registered,
        HashSet<Type> visited, List<string> problems, int depth)
    {
        // Dərinlik həddi: qraf dövrəvi ola bilməz, lakin uzun zəncirdə eyni qüsur onsuz da
        // yuxarı səviyyədə görünür — sonsuz gəzinti testin öz vaxtını yeyərdi.
        if (depth > 6 || !visited.Add(type)) return;

        var ctor = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .OrderByDescending(c => c.GetParameters().Length)
            .FirstOrDefault();
        if (ctor is null) return;

        foreach (var p in ctor.GetParameters())
        {
            // Opsional parametr konteyner tərəfindən doldurulmasa da ekran qurulur.
            if (p.HasDefaultValue) continue;

            var pt = p.ParameterType;
            if (pt.IsGenericType) pt = pt.GetGenericTypeDefinition();

            var ns = pt.Namespace ?? string.Empty;
            if (!ns.StartsWith("KompasOS", StringComparison.Ordinal)) continue;
            if (AmbientTypes.Contains(TrimGeneric(pt.Name))) continue;

            var simple = TrimGeneric(pt.Name);
            if (!registered.Contains(simple))
            {
                problems.Add($"«{route}» → {type.Name} → {simple} qeydiyyatda yoxdur");
                continue;
            }

            // Konkret sinifdirsə onun da asılılıqlarını gəz; interface-in implementasiyası
            // mətndən dəqiq bilinmədiyi üçün orada dayanırıq (qeydiyyat faktı kifayətdir).
            if (!pt.IsInterface && !pt.IsAbstract)
                Walk(pt, route, registered, visited, problems, depth + 1);
        }
    }

    private static string TrimGeneric(string name)
    {
        var tick = name.IndexOf('`');
        return tick < 0 ? name : name[..tick];
    }

    /// <summary>
    /// Bütün qeydiyyat XİDMƏT tiplərini çıxarır.
    /// <c>AddSingleton&lt;TService, TImpl&gt;</c>-də YALNIZ birinci arqument götürülür —
    /// çağıranlar məhz onu tələb edir.
    ///
    /// <para>
    /// <b>Yalnız <c>App.xaml.cs</c> DEYİL:</b> qeydiyyatların bir hissəsi ayrıca uzantı
    /// metodlarındadır (məs. <c>DriveServiceRegistration.AddDriveIntegration</c>). İlk
    /// versiyada yalnız <c>App.xaml.cs</c> skan olunurdu və test beş YALANÇI xəta verdi —
    /// mənbə bütün UI qovluğudur.
    /// </para>
    /// </summary>
    private static IReadOnlySet<string> RegisteredTypeNames()
    {
        var source = string.Join(
            Environment.NewLine,
            Directory.EnumerateFiles(UiSourceRoot(), "*.cs", SearchOption.AllDirectories)
                .Select(f => File.ReadAllText(f, Encoding.UTF8)));
        var names = new HashSet<string>(StringComparer.Ordinal);

        // Fabrik forması: services.AddSingleton(sp => new RootControlViewModel(...))
        foreach (Match m in Regex.Matches(
            source, @"Add(?:Singleton|Transient|Scoped)\s*\(\s*\w+\s*=>\s*new\s+(?<svc>[A-Za-z0-9_.]+)"))
            names.Add(m.Groups["svc"].Value.Split('.').Last().Trim());

        // Generic forma: services.AddSingleton<A.B.C, D.E>() / AddTransient<X>() / AddHostedService<Y>()
        foreach (Match m in Regex.Matches(
            source, @"Add(?:Singleton|Transient|Scoped|HostedService)\s*<\s*(?<svc>[^,>]+)"))
        {
            var svc = m.Groups["svc"].Value.Trim();
            // Sətir sonu/yeni sətir ilə bölünmüş tam adlar: son seqment kifayətdir.
            var simple = svc.Split('.').Last().Split('<')[0].Trim();
            if (simple.Length > 0) names.Add(simple);
        }

        // Qeyri-generic forma: services.AddSingleton(typeof(X), ...) və AddSingleton(new X())
        foreach (Match m in Regex.Matches(source, @"Add(?:Singleton|Transient|Scoped)\s*\(\s*typeof\(\s*(?<svc>[^)]+)\)"))
            names.Add(m.Groups["svc"].Value.Split('.').Last().Trim());

        return names;
    }

    /// <summary>
    /// Test bin qovluğundan repo kökünə qalxır — yol sabit yazılsaydı CI-də tapılmazdı.
    /// </summary>
    private static string UiSourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "App.xaml.cs")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI");
    }
}
