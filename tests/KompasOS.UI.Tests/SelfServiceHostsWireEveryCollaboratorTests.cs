using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// KART ƏMRLƏRİNİN QOŞQUSU TAM OLMALIDIR — yarımçıq qoşqu SÜKUTLA ölü düymə verir.
///
/// <para>
/// <b>Nə sınmışdı.</b> <c>EmployeeHomeViewModel</c> kart əmrlərini (məzuniyyət sorğusu,
/// filial köçürməsi, açıq növbə, təhvil qeydi, çıxış, fasilə) icra etmək üçün DÖRD
/// bağlantı tələb edir: <c>Actions</c>, <c>Context</c>, <c>ReloadRequested</c> və iki
/// hadisəyə abunə. Kiosk qabığı hamısını qururdu; «Şəxsi kabinet» isə yalnız birini.
/// </para>
///
/// <para>
/// Nəticə ən pis formada idi — <b>heç bir xəta yoxdur</b>. «Çıxış» hadisə atırdı və onu
/// tutan yox idi: tam sükut, jurnalda bir sətir belə yoxdur. Qalan əmrlər isə
/// <c>RunActionAsync</c>-in birinci qapısına çırpılıb «Bu terminal əməliyyatlar üçün
/// konfiqurasiya olunmayıb» yazırdı — yəni mesaj istifadəçini MÖVCUD OLMAYAN bir
/// konfiqurasiya problemini axtarmağa göndərirdi.
/// </para>
///
/// <para>
/// Bağlantı auditi (<c>BindingErrorRecorder</c>) bu sinfi TUTA BİLMİR: XAML tərəfdə hər
/// şey düzgündür, əmrlər mövcuddur və bağlanır. Qüsur C# tərəfdədir — ona görə ayrıca
/// mətn skanı lazımdır.
/// </para>
/// </summary>
public class SelfServiceHostsWireEveryCollaboratorTests
{
    /// <summary>
    /// Kart modelini işlədən hər ekran bunların HAMISINI qurmalıdır.
    /// Hər sətir bir «sükutla ölü düymə» sinfidir.
    /// </summary>
    /// <remarks>
    /// <b><c>UnlessHidden</c> — yeganə qanuni imtina yolu.</b> Bağlantını sadəcə YAZMAMAQ
    /// qadağandır; lakin həmin əmri doğuran DÜYMƏ o ekranda ümumiyyətlə göstərilmirsə,
    /// bağlantı da lazım deyil. Onda host bunu AÇIQ bildirməlidir (<c>Show… = false</c>) —
    /// yəni «unudulub» ilə «qəsdən yoxdur» mətndə fərqlənir.
    /// <c>null</c> = imtina yolu YOXDUR.
    /// </remarks>
    private static readonly (string Fragment, string Why, string? UnlessHidden)[] Required =
    {
        (".Actions =",          "kart əmrləri («Köçürmə istə», «Məzuniyyət istə») işləməz", null),
        (".Context =",          "əmrlər tenant/mağaza kimliyini tapmaz", null),
        (".ReloadRequested =",  "əməliyyatdan sonra kartlar köhnə qalar", null),

        // «Fasiləyə çıx»-ın imtina yolu YOXDUR: Şəxsi kabinet altlıqdakı nüsxəni gizlədir
        // (`ShowBreakInFooter = false`), lakin ekranın ÖZ yuxarı zolağında eyni əmr qalır —
        // yəni bağlantı orada da zəruridir.
        ("BreakRequested +=",   "«Fasiləyə çıx» düyməsi heç nə etməz", null),

        // «Çıxış» Şəxsi kabinetdə TAMAMİLƏ götürülüb (2026-09-22, sahibin qərarı): sistemdən
        // çıxış yan menyudadır. Kioskda isə yan menyu yoxdur, ona görə orada həm düymə,
        // həm bağlantı qalır — qapı məhz bu fərqi qoruyur.
        ("LogoutRequested +=",  "«Çıxış» düyməsi heç nə etməz — tam sükut",
                                "ShowLogoutInFooter = false"),
    };

    /// <summary>
    /// <b>SAHİB</b> — kart modelinin bağlantılarından ƏN AZI BİRİNİ quran fayl.
    ///
    /// <para>
    /// Aşkarlama tipin elanına görə DEYİL: kiosk qabığı onu sadə sahə kimi saxlayır
    /// (<c>EmployeeHomeViewModel _homeVm;</c>), Şəxsi kabinet isə xassə kimi
    /// (<c>Home { get; } = new();</c>) — bir naxış ikisini birdən tutmurdu və skan
    /// yalnız bir sahib tapırdı.
    /// </para>
    ///
    /// <para>
    /// Qayda öz-özünə tutarlıdır: <b>birini quran hamısını qurmalıdır</b>. Kart modelini
    /// yalnız GÖSTƏRƏN (heç nə qoşmayan) fayl sahib sayılmır və tələb ona aid deyil.
    /// </para>
    /// </summary>
    private static readonly Regex Owns = new(
        @"\.Actions\s*=|\.Context\s*=|BreakRequested\s*\+=|LogoutRequested\s*\+=",
        RegexOptions.Compiled);

    [Fact]
    public void Every_host_of_the_employee_home_card_model_wires_all_collaborators()
    {
        var hosts = HostFiles();

        // DÖŞƏMƏ 1: kiosk terminalı (ikinci sahib) 2026-09-27-də silindi — indi yeganə sahib
        // «Şəxsi kabinet»dir. Sıfır tapılsa skan sınıb, yəni test heç nəyi yoxlamır.
        Assert.True(hosts.Count >= 1,
            $"Heç bir sahib tapılmadı — skan sınmış ola bilər (Şəxsi kabinet ən azı birdir).");

        var problems = new List<string>();

        foreach (var (path, text) in hosts)
        {
            foreach (var (fragment, why, unlessHidden) in Required)
            {
                if (text.Contains(fragment, StringComparison.Ordinal)) continue;

                if (unlessHidden is not null && text.Contains(unlessHidden, StringComparison.Ordinal))
                    continue;   // düymə göstərilmir — bağlantı da lazım deyil

                var escape = unlessHidden is null
                    ? string.Empty
                    : $" (və ya düyməni açıq şəkildə gizlədin: «{unlessHidden}»)";
                problems.Add($"{Path.GetFileName(path)} → «{fragment}» yoxdur: {why}{escape}.");
            }
        }

        Assert.True(problems.Count == 0,
            "Kart modelinin qoşqusu yarımçıqdır — həmin düymələr SÜKUTLA işləməyəcək "
            + "(nə xəta, nə jurnal sətri):"
            + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    /// <summary>
    /// Sahib faylları: <c>EmployeeHomeViewModel</c>-i yaradan və ya saxlayan ekran modelləri.
    /// Kart modelinin ÖZÜ və testlər kənarda qalır.
    /// </summary>
    private static IReadOnlyList<(string Path, string Text)> HostFiles()
    {
        var root = Path.Combine(UiRoot(), "ViewModels");

        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetFileName(f).Equals("EmployeeHomeViewModel.cs", StringComparison.OrdinalIgnoreCase))
            .Select(f => (Path: f, Text: File.ReadAllText(f, Encoding.UTF8)))
            .Where(x => Owns.IsMatch(x.Text))
            .ToList();
    }

    private static string UiRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI");
    }
}
