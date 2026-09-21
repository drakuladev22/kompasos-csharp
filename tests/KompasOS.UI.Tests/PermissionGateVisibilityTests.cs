using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Y-58 — «GÖRMƏK = SƏLAHİYYƏT». CLAUDE.md-nin qırmızı xətti:
/// <i>«the UI never renders content a role isn't authorized for, <b>even in a disabled
/// state</b>»</i>.
///
/// <para>
/// <b>Tapılan hal.</b> On iki nöqtədə icazə qapısı <c>IsEnabled="{Binding CanEdit}"</c>
/// şəklində yazılmışdı. Boz-lanmış forma məzmunu YENƏ DƏ render edir: icazəsi olmayan
/// istifadəçi bütün sahə adlarını, düymələri və mövcud əməliyyatların tam siyahısını
/// görürdü — yəni sistemin səlahiyyət səthi hər baxıcıya sızırdı. Üstəlik «bozdursa,
/// deməli mənim rolum azdır» siqnalı sosial mühəndislik üçün hazır xəritədir.
/// </para>
///
/// <para>
/// <b>Niyə test STRUKTURDUR, siyahı deyil.</b> Bu, tək səhv deyil, bir SİNİFdir — altı
/// ayrı ekranda eyni naxış təkrarlanmışdı. Sabit siyahı yazsaq, on üçüncü ekran sabah
/// yenə <c>IsEnabled</c> ilə gələr. Ona görə icazə xassələrinin siyahısı ViewModel-lərdən
/// AVTOMATİK çıxarılır: gövdəsində <c>HasPermission(</c>, <c>HasFlag(Permission.</c> və ya
/// <c>ActorRole</c> keçən hər <c>bool</c> xassə — və onlara istinad edən hər digər
/// <c>bool</c> xassə (tranzitiv) — icazə qapısı sayılır. Yeni ekran yazan hər kəs qaydanı
/// avtomatik alır.
/// </para>
///
/// <para>
/// <b>YALANÇI MÜSBƏTƏ diqqət.</b> Bütün <c>IsEnabled</c> pisdir demirik. <c>IsBusy</c>
/// inversiyası, sətir vəziyyəti (<c>IsActive</c>), seçim (<c>HasSelection</c>), iş axını
/// vəziyyəti (<c>CanStartShift</c> = növbə vəziyyəti) — bunlar İCAZƏ deyil, VƏZİYYƏTdir
/// və <c>IsEnabled</c> onlar üçün DÜZGÜN vasitədir: istifadəçi düyməni görməli, amma
/// niyə indi işləmədiyini anlamalıdır. Ona görə süzgəc icazə mənbəyinə görə işləyir,
/// ad naxışına görə YOX.
/// </para>
/// </summary>
public class PermissionGateVisibilityTests
{
    /// <summary>
    /// Xassə gövdəsində bunlardan biri varsa — bu, İCAZƏ qapısıdır.
    /// <c>ActorRole</c> də daxildir: rol müqayisəsi icazə yoxlaması ilə eyni sinifdir.
    /// </summary>
    private static readonly string[] PermissionMarkers =
    {
        "HasPermission(",
        "HasFlag(Permission.",
        "ActorRole",
    };

    // ─────────────────────────── 1. STRUKTUR İNVARİANTI ───────────────────────────

    [Fact]
    public void No_permission_property_is_bound_to_IsEnabled()
    {
        var permissionProperties = DiscoverPermissionProperties();
        Assert.NotEmpty(permissionProperties); // skan işləyirmi (boş dəst = sükutla keçən test)

        var offenders = new List<string>();

        foreach (var file in XamlFiles())
        {
            var text = StripComments(File.ReadAllText(file));
            foreach (Match m in Regex.Matches(text, @"IsEnabled\s*=\s*""\{\s*Binding\s+(?:Path\s*=\s*)?([\w.]+)"))
            {
                var bound = m.Groups[1].Value.Split('.').LastOrDefault() ?? string.Empty;
                if (!permissionProperties.Contains(bound)) continue;

                var line = text.Take(m.Index).Count(ch => ch == '\n') + 1;
                offenders.Add($"{Path.GetFileName(file)}:{line} → IsEnabled=\"{{Binding …{bound}}}\"");
            }
        }

        Assert.True(offenders.Count == 0,
            "İCAZƏ qapısı `IsEnabled`-ə bağlanıb — deaktiv məzmun DA render olunur və " +
            "mövcud səlahiyyət səthini sızdırır (CLAUDE.md: «even in a disabled state»). " +
            "Qapını `Visibility`-yə keçir; qalan VƏZİYYƏT şərti (`IsBusy`, seçim, sətir " +
            "statusu) ayrıca xassəyə çıxarılıb `IsEnabled`-də qala bilər.\n  "
            + string.Join("\n  ", offenders));
    }

    // ─────────────────────────── 2. REQRESSİYA SANCAĞI ───────────────────────────

    /// <summary>
    /// Raportda göstərilən 12 nöqtənin hər biri. Struktur invariantı (1) onsuz da tutur,
    /// lakin bu test POZİTİV tərəfi də sancaqlayır: qapı sadəcə SİLİNMƏMƏLİ, məhz
    /// <c>Visibility</c>-yə keçməlidir. Sadəcə <c>IsEnabled</c>-i silmək testi (1)
    /// keçirərdi, amma icazəsiz istifadəçiyə düyməni İŞLƏK verərdi.
    /// </summary>
    [Theory]
    // «Kiosk-ı başlat» düyməsi 2026-09-21-də GÖTÜRÜLDÜ (kiosk anlayışı ləğv olundu),
    // ona görə sətir də silindi — qapısı olmayan xassəni yoxlamaq mənasızdır.
    [InlineData("Catalog/CatalogManagementView.xaml", "CanEditWorkModes")]
    [InlineData("Catalog/CatalogManagementView.xaml", "CanEditFineTypes")]
    [InlineData("Catalog/CatalogManagementView.xaml", "CanEditLeaveTypes")]
    [InlineData("Campaigns/CampaignPeriodsView.xaml", "CanManage")]
    [InlineData("Dashboard/DashboardBuilderView.xaml", "CanEdit")]
    [InlineData("Attendance/DailyAttendanceSheetView.xaml", "CanFill")]
    [InlineData("Attendance/DailyAttendanceSheetView.xaml", "ShowConfirmAction")]
    [InlineData("Attendance/DailyAttendanceSheetView.xaml", "ShowReopenAction")]
    public void Reported_gate_is_bound_to_Visibility_and_not_to_IsEnabled(string relativeView, string property)
    {
        var text = StripComments(File.ReadAllText(Path.Combine(ViewsRoot(), relativeView.Replace('/', Path.DirectorySeparatorChar))));

        Assert.True(
            Regex.IsMatch(text, $@"Visibility\s*=\s*""\{{\s*Binding\s+(?:Path\s*=\s*)?(?:DataContext\.)?{Regex.Escape(property)}\b"),
            $"{relativeView}: `{property}` qapısı `Visibility`-də gözlənilir — tapılmadı.");

        Assert.False(
            Regex.IsMatch(text, $@"IsEnabled\s*=\s*""\{{\s*Binding\s+(?:Path\s*=\s*)?(?:DataContext\.)?{Regex.Escape(property)}\b"),
            $"{relativeView}: `{property}` hələ də `IsEnabled`-ə bağlıdır.");
    }

    // ─────────────────────────── 3. YALANÇI MÜSBƏT SƏRHƏDİ ───────────────────────────

    /// <summary>
    /// <c>DbSwitchView</c>-dəki <c>CanExecuteSwitch</c> raportda Y-58 nöqtəsi kimi
    /// göstərilmişdi, lakin YALANÇI MÜSBƏTdir: gövdəsi <c>!IsBusy &amp;&amp;
    /// !IsReadOnlyLocked</c>-dır, yəni «başqa fasilə davam edir» VƏZİYYƏTİdir, icazə YOX.
    /// Ekranın icazə qapısı marşrutdadır (<c>can_switch_db</c>).
    ///
    /// <para>
    /// Bu test iki şeyi birdən kilidləyir: (a) düymə qəsdən <c>IsEnabled</c>-də qalır;
    /// (b) əgər kimsə sabah <c>CanExecuteSwitch</c>-ə icazə yoxlaması əlavə etsə, o zaman
    /// bu test ilə (1) invariantı BİRLİKDƏ pozulur və dəyişiklik nəzərdən qaça bilmir.
    /// </para>
    /// </summary>
    [Fact]
    public void DbSwitch_execute_button_stays_IsEnabled_because_its_gate_is_state_not_permission()
    {
        var vm = File.ReadAllText(Path.Combine(
            SourceRoot(), "ViewModels", "DbSwitch", "DbSwitchViewModel.cs"));

        var body = Regex.Match(vm, @"public\s+bool\s+CanExecuteSwitch\s*=>\s*([^;]+);");
        Assert.True(body.Success, "`CanExecuteSwitch` xassəsi tapılmadı — test köhnəlib.");
        Assert.DoesNotContain("HasPermission", body.Groups[1].Value);
        Assert.DoesNotContain("ActorRole", body.Groups[1].Value);

        var xaml = StripComments(File.ReadAllText(Path.Combine(
            ViewsRoot(), "DbSwitch", "DbSwitchView.xaml")));
        Assert.Matches(@"IsEnabled\s*=\s*""\{Binding\s+CanExecuteSwitch\}""", xaml);
    }

    // ─────────────────────────── skan köməkçiləri ───────────────────────────

    /// <summary>
    /// ViewModel-lərdən icazə qapısı olan <c>bool</c> xassələrin adlarını çıxarır.
    /// Tranzitiv: <c>ShowConfirmAction =&gt; CanFill &amp;&amp; !IsConfirmed</c> də
    /// icazə qapısıdır, çünki <c>CanFill</c>-ə söykənir.
    /// </summary>
    private static HashSet<string> DiscoverPermissionProperties()
    {
        var bodies = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(SourceRoot(), "ViewModels"), "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text, @"public\s+bool\s+(\w+)\s*=>\s*([^;]+);", RegexOptions.Singleline))
                bodies[m.Groups[1].Value] = m.Groups[2].Value;
        }

        var found = new HashSet<string>(
            bodies.Where(kv => PermissionMarkers.Any(marker => kv.Value.Contains(marker, StringComparison.Ordinal)))
                  .Select(kv => kv.Key),
            StringComparer.Ordinal);

        // Tranzitiv bağlanış — sabit nöqtəyə qədər.
        bool grew;
        do
        {
            grew = false;
            foreach (var (name, body) in bodies)
            {
                if (found.Contains(name)) continue;
                if (!found.Any(known => Regex.IsMatch(body, $@"\b{Regex.Escape(known)}\b"))) continue;
                found.Add(name);
                grew = true;
            }
        } while (grew);

        return found;
    }

    private static IEnumerable<string> XamlFiles() =>
        Directory.EnumerateFiles(SourceRoot(), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    /// <summary>XML şərhləri skanın xaricindədir — izah mətnində atribut nümunəsi ola bilər.</summary>
    private static string StripComments(string text)
        => Regex.Replace(text, @"<!--.*?-->", m => new string('\n', m.Value.Count(c => c == '\n')),
                         RegexOptions.Singleline);

    private static string ViewsRoot() => Path.Combine(SourceRoot(), "Views");

    private static string SourceRoot() => Path.Combine(RepoRoot(), "src", "KompasOS.UI");

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "KompasOS.UI")))
            dir = Path.GetDirectoryName(dir);

        Assert.NotNull(dir);
        return dir!;
    }
}
