using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// STRUKTUR QAPISI — DI-da qeydiyyatdan keçən HƏR implementasiya HƏLL OLUNA BİLİR.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>EmployeeSelfServiceActions</c> (kiosk işçi ana ekranının bütün
/// yazma yolları) konstruktorda <c>OpenShiftMarketUseCase</c> tələb edir, lakin həmin
/// use-case HEÇ BİR <c>AddSingleton</c> sətrində yox idi. MS.DI-də bu, <c>null</c>
/// QAYTARMIR — <c>InvalidOperationException: Unable to resolve service…</c> ATIR, özü də
/// ilk resolve anında. İstisna ana ekranın yüklənməsindən ƏVVƏL baş verdiyi üçün satıcının
/// kiosk ekranındakı bütün kartlar boş qalırdı; kiosk lockdown-da isə onun başqa yolu yoxdur.
/// </para>
///
/// <para>
/// <b>Niyə mövcud qapı tutmadı:</b> <see cref="EveryRouteViewIsConstructibleTests"/> yalnız
/// MARŞRUT View-larından başlayır və interfeysə çatanda dayanır — öz şərhində «interface-in
/// implementasiyası mətndən dəqiq bilinmədiyi üçün orada dayanırıq» deyir. Halbuki
/// <c>AddSingleton&lt;IService, TImpl&gt;</c> formasında implementasiya MƏTNDƏN BİLİNİR.
/// Bu test məhz o formadan implementasiyanı çıxarır və onun konstruktorunu gəzir —
/// yəni marşruta bağlı OLMAYAN xidmətlər də yoxlanılır.
/// </para>
///
/// <para>
/// <b>Niyə refleksiya + mətn (real konteyner deyil):</b> istehsalat konteynerini qurmaq
/// üçün <c>App.xaml.cs</c>-in <c>ConfigureServices</c>-ini işə salmaq lazımdır, o isə
/// WPF <c>Application</c>, config faylı və DB bağlantısı tələb edir — CI-də mümkün deyil.
/// Mətn skanı bağlantısız işləyir və eyni sinif qüsuru tutur.
/// </para>
/// </summary>
public class EveryRegisteredImplementationIsConstructibleTests
{
    /// <summary>
    /// Yoxlanan implementasiya sayının aşağı həddi — skan sınıb sıfır tapsaydı test sükutla
    /// mənasızlaşardı (ən təhlükəli yalançı təhlükəsizlik).
    /// </summary>
    private const int MinimumImplementationsExpected = 60;

    /// <summary>
    /// Konteynerin özünün verdiyi və ya çərçivəyə aid tiplər — qeydiyyat tələb etmir.
    /// </summary>
    private static readonly HashSet<string> AmbientTypes = new(StringComparer.Ordinal)
    {
        "ILogger", "ILoggerFactory", "IServiceProvider", "IServiceScopeFactory",
        "IConfiguration", "IHostEnvironment", "IHostApplicationLifetime",
    };

    [Fact]
    public void Qeydiyyatlı_hər_implementasiyanın_asılılıqları_da_qeydiyyatlıdır()
    {
        var (services, implementations) = ParseRegistrations();

        Assert.True(
            implementations.Count >= MinimumImplementationsExpected,
            $"Yalnız {implementations.Count} implementasiya tapıldı — gözlənilən ən azı "
            + $"{MinimumImplementationsExpected}. Skanın özü sınmış ola bilər.");

        var assemblies = new[]
        {
            typeof(KompasOS.UI.App).Assembly,
            typeof(KompasOS.Core.Domain.Auth.Permission).Assembly,
            typeof(KompasOS.Infrastructure.Database.SystemClock).Assembly,
        };

        var problems = new List<string>();

        foreach (var implName in implementations.OrderBy(x => x, StringComparer.Ordinal))
        {
            var type = assemblies
                .SelectMany(a => a.GetTypes())
                .FirstOrDefault(t => t.Name == implName && !t.IsAbstract && !t.IsInterface);

            // Tip tapılmadısa bu testin işi deyil (ad uyğunsuzluğu ola bilər) — səssizcə keç.
            if (type is null) continue;

            var ctor = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                           .OrderByDescending(c => c.GetParameters().Length)
                           .FirstOrDefault();
            if (ctor is null) continue;

            foreach (var p in ctor.GetParameters())
            {
                if (p.HasDefaultValue) continue;

                var pt = p.ParameterType;
                if (pt.IsGenericType) pt = pt.GetGenericTypeDefinition();

                var ns = pt.Namespace ?? string.Empty;
                if (!ns.StartsWith("KompasOS", StringComparison.Ordinal)) continue;

                var simple = TrimGeneric(pt.Name);
                if (AmbientTypes.Contains(simple)) continue;
                if (services.Contains(simple)) continue;

                problems.Add($"{implName} → «{simple}» qeydiyyatda yoxdur "
                             + $"(ctor parametri «{p.Name}»)");
            }
        }

        Assert.True(
            problems.Count == 0,
            "Qeydiyyatlı implementasiyanın asılılığı konteynerdə YOXDUR — ilk resolve anında "
            + "`InvalidOperationException: Unable to resolve service…` atılacaq:"
            + Environment.NewLine
            + string.Join(Environment.NewLine, problems.Distinct().OrderBy(x => x, StringComparer.Ordinal)));
    }

    /// <summary>
    /// Qeydiyyat sətirlərindən (a) XİDMƏT tiplərini, (b) İMPLEMENTASİYA tiplərini çıxarır.
    /// <c>AddSingleton&lt;A, B&gt;</c> → xidmət <c>A</c>, implementasiya <c>B</c>;
    /// <c>AddSingleton&lt;A&gt;</c> → hər ikisi <c>A</c>.
    /// </summary>
    private static (HashSet<string> Services, HashSet<string> Implementations) ParseRegistrations()
    {
        var services = new HashSet<string>(StringComparer.Ordinal);
        var implementations = new HashSet<string>(StringComparer.Ordinal);

        // Qeydiyyatlar bir neçə faylda ola bilər (App.xaml.cs + uzantı sinifləri).
        foreach (var file in Directory.EnumerateFiles(UiSourceRoot(), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            var text = File.ReadAllText(file, Encoding.UTF8);

            foreach (Match m in Regex.Matches(
                         text,
                         @"Add(?:Singleton|Transient|Scoped|HostedService)\s*<\s*(?<a>[^,<>]+?)\s*(?:,\s*(?<b>[^<>]+?)\s*)?>\s*\("))
            {
                var a = LastSegment(m.Groups["a"].Value);
                var b = m.Groups["b"].Success ? LastSegment(m.Groups["b"].Value) : null;

                if (a.Length > 0) services.Add(a);
                implementations.Add(b ?? a);
            }

            // Fabrik lambdası. NAXIŞ İKİ FORMADADIR və hər ikisi sayılmalıdır:
            //   (a) ifadə gövdəsi   → `sp => new Konkret(...)`
            //   (b) BLOK gövdəsi    → `sp => { var x = new Konkret(...); ... return x; }`
            // Əvvəl yalnız (a) tutulurdu və `JobRunnerUseCase` — məhz (b) formasında
            // qeydiyyatlı — «qeydiyyatsız» kimi göstərilirdi. Yalançı xəbərdarlıq testi
            // mənasızlaşdırır, ona görə sadəcə `new Konkret(` axtarılır.
            foreach (Match m in Regex.Matches(text, @"new\s+([A-Za-z0-9_.]+)\s*\("))
                services.Add(LastSegment(m.Groups[1].Value));
        }

        return (services, implementations);
    }

    private static string LastSegment(string typeName)
    {
        var trimmed = typeName.Trim();
        var tick = trimmed.IndexOf('<');
        if (tick >= 0) trimmed = trimmed[..tick];
        var dot = trimmed.LastIndexOf('.');
        return dot < 0 ? trimmed : trimmed[(dot + 1)..];
    }

    private static string TrimGeneric(string name)
    {
        var tick = name.IndexOf('`');
        return tick < 0 ? name : name[..tick];
    }

    private static string UiSourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI");
    }
}
