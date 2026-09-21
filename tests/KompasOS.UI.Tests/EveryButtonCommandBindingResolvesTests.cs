using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Input;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// HƏR DÜYMƏNİN KOMANDA BAĞLANTISI HƏQİQƏTƏN MÖVCUDDUR.
///
/// <para>
/// <b>Niyə bu test var:</b> WPF-də səhv yazılmış <c>Command="{Binding YoxOlanCommand}"</c>
/// <b>heç bir xəta vermir</b> — binding sükutla uğursuz olur və düymə sadəcə söndürülmüş
/// görünür. Nə build, nə də mövcud testlər bunu tuturdu. Ekran əlavə edən hər dəyişiklik bu
/// riski gətirir: ViewModel-də komandanın adı dəyişəndə XAML tərəfi susur.
/// </para>
///
/// <para>
/// <b>İki qat yoxlama:</b>
/// <list type="number">
/// <item>Səhifə səviyyəsindəki binding-lər — code-behind konstruktorundan tapılan
/// ViewModel-də MÜTLƏQ olmalıdır (dəqiq hədəf məlumdur).</item>
/// <item><c>DataTemplate</c> içindəki binding-lər — DataContext sətir elementidir və statik
/// olaraq bilinmir, ona görə UI assembly-sindəki İSTƏNİLƏN public tipdə axtarılır. Bu, daha
/// zəif zəmanətdir, lakin tamamilə mövcud olmayan komandanı yenə tutur.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Nə YOXLANMIR:</b> <c>RelativeSource</c>, <c>ElementName</c> və <c>Source=</c> daşıyan
/// binding-lər — onların hədəfi ViewModel deyil və statik yoxlanışı yalançı xəta verərdi.
/// </para>
/// </summary>
public sealed class EveryButtonCommandBindingResolvesTests
{
    /// <summary>
    /// Yoxlanan binding sayının aşağı həddi. Hazırda 92 XAML faylında 200-dən çox binding var;
    /// hədd qəsdən aşağı seçilib ki, ekran silinəndə yalançı uğursuzluq verməsin — məqsəd
    /// testin ÖZÜNÜN sınmasını tutmaqdır, dəqiq sayı kilidləmək deyil.
    /// </summary>
    private const int MinimumBindingsExpected = 150;

    /// <summary>
    /// <c>Command="{Binding Foo}"</c> / <c>Command="{Binding Path=Foo}"</c>. Sadə yol
    /// ifadələri (nöqtəsiz) tutulur — nöqtəli yollar ayrıca hala düşür və atılır.
    /// </summary>
    private static readonly Regex CommandBinding = new(
        @"\bCommand\s*=\s*""\{\s*Binding\s+(?:Path\s*=\s*)?(?<expr>[^}""]+)\}""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    [Fact]
    public void Every_command_binding_has_a_matching_ICommand_property()
    {
        var viewsRoot = ViewsRoot();
        var uiAssembly = typeof(KompasOS.UI.Services.ProductionRoutePolicies).Assembly;
        var problems = new List<string>();
        var checkedCount = 0;

        foreach (var xaml in Directory.EnumerateFiles(viewsRoot, "*.xaml", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(xaml, Encoding.UTF8);
            var templateSpans = DataTemplateSpans(text);
            var pageVm = ResolvePageViewModel(xaml, uiAssembly);

            foreach (Match m in CommandBinding.Matches(text))
            {
                var expr = m.Groups["expr"].Value.Trim();
                if (ShouldSkip(expr)) continue;

                var name = expr.Split(',')[0].Trim();
                if (name.Length == 0 || name.Contains('.')) continue;

                checkedCount++;
                var insideTemplate = templateSpans.Any(s => m.Index >= s.Start && m.Index < s.End);
                var file = Path.GetFileName(xaml);
                var line = LineOf(text, m.Index);

                if (!insideTemplate && pageVm is not null)
                {
                    if (!HasCommand(pageVm, name))
                        problems.Add($"{file}:{line} → {pageVm.Name}.{name} YOXDUR");
                }
                else if (!AnyTypeHasCommand(uiAssembly, name))
                {
                    problems.Add($"{file}:{line} → heç bir ViewModel-də «{name}» yoxdur");
                }
            }
        }

        Assert.True(
            problems.Count == 0,
            "Bağlanmayan komanda binding-i — həmin düymə sükutla İŞLƏMİR:" +
            Environment.NewLine + string.Join(Environment.NewLine, problems));

        // DÖŞƏMƏ: testin özü sınıb SIFIR binding yoxlamamalıdır. Regex və ya yol tapılması
        // pozulsaydı, test yaşıl qalıb heç nə qorumazdı — bu, ən təhlükəli yalançı təhlükəsizlikdir.
        Assert.True(
            checkedCount >= MinimumBindingsExpected,
            $"Yalnız {checkedCount} komanda binding-i yoxlandı — gözlənilən ən azı " +
            $"{MinimumBindingsExpected}. Testin öz axtarışı sınmış ola bilər.");
    }

    /// <summary>
    /// Hər ekranın ViewModel-i tapıla bilməlidir — əks halda yuxarıdakı test sükutla
    /// «DataTemplate» qatına düşər və zəmanət zəifləyər.
    /// </summary>
    [Fact]
    public void Every_view_with_commands_has_a_resolvable_viewmodel()
    {
        var viewsRoot = ViewsRoot();
        var uiAssembly = typeof(KompasOS.UI.Services.ProductionRoutePolicies).Assembly;
        var unresolved = new List<string>();

        foreach (var xaml in Directory.EnumerateFiles(viewsRoot, "*.xaml", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(xaml, Encoding.UTF8);
            if (!CommandBinding.IsMatch(text)) continue;

            // Yalnız DataTemplate-dən KƏNAR binding daşıyan fayllar üçün ViewModel məcburidir.
            var spans = DataTemplateSpans(text);
            var hasPageLevel = CommandBinding.Matches(text)
                .Any(m => !ShouldSkip(m.Groups["expr"].Value.Trim())
                          && !spans.Any(s => m.Index >= s.Start && m.Index < s.End));
            if (!hasPageLevel) continue;

            if (ResolvePageViewModel(xaml, uiAssembly) is null)
                unresolved.Add(Path.GetFileName(xaml));
        }

        Assert.True(
            unresolved.Count == 0,
            "Bu ekranların ViewModel-i code-behind konstruktorundan tapılmadı — " +
            "komanda yoxlaması onlar üçün zəifləyir:" +
            Environment.NewLine + string.Join(Environment.NewLine, unresolved));
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private static bool ShouldSkip(string expr) =>
        expr.Contains("RelativeSource", StringComparison.OrdinalIgnoreCase)
        || expr.Contains("ElementName", StringComparison.OrdinalIgnoreCase)
        || expr.Contains("Source=", StringComparison.OrdinalIgnoreCase);

    private static bool HasCommand(Type vm, string name) =>
        vm.GetProperty(name, BindingFlags.Public | BindingFlags.Instance) is { } p
        && typeof(ICommand).IsAssignableFrom(p.PropertyType);

    private static bool AnyTypeHasCommand(Assembly assembly, string name) =>
        assembly.GetTypes().Any(t => HasCommand(t, name));

    /// <summary>
    /// ViewModel-i İKİ yoldan tapır:
    /// <list type="number">
    ///   <item>code-behind konstruktoru — <c>public XView(XViewModel vm)</c>;</item>
    ///   <item>XAML-dəki <c>d:DataContext="{d:DesignInstance Type=vm:XViewModel}"</c>.</item>
    /// </list>
    ///
    /// <para>
    /// <b>Niyə ikinci yol lazım oldu:</b> DataContext-i VALİDEYNDƏN miras alan fəsil
    /// nəzarətləri (məs. <c>EmployeeProfileCard</c> — eyni gövdə həm «Profil» ekranında,
    /// həm «İşçilər» siyahısının sağ panelində işlənir) parametrsiz konstruktora
    /// məcburdur: XAML onları <c>&lt;profile:EmployeeProfileCard /&gt;</c> kimi qurur.
    /// Onlara süni VM parametri əlavə etsəydik, həmin parametr HEÇ VAXT işlənməyən
    /// ölü kod olardı. <c>d:DesignInstance</c> isə WPF-in öz standart elanıdır: həm
    /// dizayner IntelliSense-i verir, həm də bu testə gözlənilən tipi bildirir.
    /// </para>
    /// </summary>
    private static Type? ResolvePageViewModel(string xamlPath, Assembly uiAssembly)
    {
        var codeBehind = xamlPath + ".cs";
        if (File.Exists(codeBehind))
        {
            var src = File.ReadAllText(codeBehind, Encoding.UTF8);
            var ctor = Regex.Match(src, @"public\s+\w+\s*\(\s*(?<vm>[A-Za-z0-9_.]*ViewModel)\s+\w+");
            if (ctor.Success && Lookup(uiAssembly, ctor.Groups["vm"].Value) is { } fromCtor)
                return fromCtor;
        }

        var xaml = File.ReadAllText(xamlPath, Encoding.UTF8);
        var design = Regex.Match(
            xaml,
            @"d:DataContext\s*=\s*""\{\s*d:DesignInstance\s+(?:Type\s*=\s*)?(?<vm>[A-Za-z0-9_.:]*ViewModel)");

        return design.Success ? Lookup(uiAssembly, design.Groups["vm"].Value) : null;
    }

    /// <summary>XAML prefiksi (<c>vm:</c>) və ad məkanı atılır — yalnız sadə ad qalır.</summary>
    private static Type? Lookup(Assembly uiAssembly, string raw)
    {
        var simple = raw.Split(':').Last().Split('.').Last();
        return uiAssembly.GetTypes().FirstOrDefault(t => t.Name == simple);
    }

    private static IReadOnlyList<(int Start, int End)> DataTemplateSpans(string text)
    {
        var spans = new List<(int, int)>();
        var depth = 0;
        var start = 0;

        foreach (Match m in Regex.Matches(text, @"<DataTemplate\b|</DataTemplate>|/>"))
        {
            if (m.Value.StartsWith("<DataTemplate", StringComparison.Ordinal))
            {
                if (depth == 0) start = m.Index;
                depth++;
            }
            else if (m.Value == "</DataTemplate>")
            {
                depth--;
                if (depth == 0) spans.Add((start, m.Index));
                if (depth < 0) depth = 0;   // pozulmuş XAML testi çökdürməsin
            }
        }

        return spans;
    }

    private static int LineOf(string text, int index) =>
        text.Take(index).Count(c => c == '\n') + 1;

    /// <summary>
    /// Test bin qovluğundan repo kökünə qalxır. Yol sabit yazılsaydı, CI-də (fərqli
    /// checkout kökü) test tapa bilməzdi.
    /// </summary>
    private static string ViewsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI", "Views");
    }
}
