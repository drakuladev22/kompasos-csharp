using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// MODAL PƏNCƏRƏLƏR: SAHİB TƏYİNİ VƏ MƏRKƏZLƏŞDİRMƏ.
///
/// <para>
/// <b>Qüsur 1 — ÇÖKMƏ.</b> «Ehtiyat nüsxə və Bərpa» ekranında «Bərpa et» düyməsi prosesi
/// öldürürdü:
/// <code>
/// System.ArgumentException: Cannot set Owner property to itself.
///    at System.Windows.Window.set_Owner(Window value)
///    at ConfirmRestoreWindow.Prompt(...)
///    at BackupAccessViewModel.Restore(...)
/// </code>
/// <c>ConfirmRestoreWindow</c> <c>WindowOwnerHelper</c>-i yan keçib birbaşa
/// <c>Owner = Application.Current?.MainWindow</c> yazırdı; həmin anda <c>MainWindow</c>
/// yaradılmaqda olan pəncərənin ÖZÜ idi. İstisna <c>AsyncRelayCommand</c>-in davamında
/// dispatcher-ə çıxdığı üçün tutulmurdu.
/// </para>
///
/// <para>
/// <b>Qüsur 2 — MƏRKƏZ.</b> XAML-lərdə <c>WindowStartupLocation="CenterOwner"</c> yazılıb,
/// lakin owner təyin olunmayanda WPF bu rejimi <c>Manual</c> kimi işlədir və pəncərə
/// <c>Left=0, Top=0</c> — ekranın SOL-YUXARI küncünə düşür. İstifadəçinin «nə tam ekranda,
/// nə kiçildilmiş pəncərədə mərkəzdə deyil» şikayəti məhz budur.
/// </para>
/// </summary>
public sealed class ModalOwnerAndCenteringTests
{
    /// <summary>
    /// <b>QAPI:</b> heç bir modal <c>Owner</c>-i birbaşa <c>Application…MainWindow</c>-dan
    /// təyin etmir. Tək icazəli yol <see cref="KompasOS.UI.Services.WindowOwnerHelper"/>-dir
    /// (və ya <c>KompasDialog</c>-un öz daxili, eyni yoxlamaları edən qolu).
    /// </summary>
    [Fact]
    public void No_window_assigns_Owner_straight_from_the_application_main_window()
    {
        var offenders = SourceFiles()
            .Where(f => Regex.IsMatch(
                WithoutComments(f),
                @"Owner\s*=\s*Application\.Current\s*\??\.\s*MainWindow"))
            .Select(Rel)
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "Bu fayllar `Owner`-i birbaşa təyin edir və «Cannot set Owner property to itself» "
            + "ilə prosesi öldürə bilər. `WindowOwnerHelper.SetOwnerToMainWindow` işlədin:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    /// <summary>
    /// Helper hər üç şərti yoxlayır: <c>null</c> deyil, ÖZÜ deyil, GÖRÜNƏNdir.
    /// Üçüncüsü olmadan hələ göstərilməmiş pəncərəyə bağlamaq
    /// <c>InvalidOperationException</c> verir.
    /// </summary>
    [Fact]
    public void The_owner_helper_guards_self_and_visibility()
    {
        var code = WithoutComments(HelperPath());

        Assert.Contains("ReferenceEquals", code, StringComparison.Ordinal);
        Assert.Contains("IsVisible", code, StringComparison.Ordinal);
    }

    /// <summary>
    /// Owner tapılmayanda helper AÇIQ şəkildə ekran mərkəzinə keçir — `CenterOwner`
    /// sahibsiz halda sol-yuxarı künc deməkdir.
    /// </summary>
    [Fact]
    public void Without_an_owner_the_helper_falls_back_to_center_screen()
    {
        var code = WithoutComments(HelperPath());

        Assert.Contains("WindowStartupLocation.CenterScreen", code, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ehtiyat nüsxə ekranının modalları (qovluq, bərpa şifrəsi) try blokunun İÇİNDƏ çağırılır —
    /// orada atılan istisna ekranda görünməlidir, prosesi öldürməməlidir. (Köhnə
    /// <c>ConfirmRestoreWindow</c> məhz belə prosesi öldürmüşdü; o, saxta bərpa ilə birlikdə silinib.)
    /// </summary>
    [Fact]
    public void The_backup_screen_prompts_run_inside_guarded_blocks()
    {
        var code = WithoutComments(Path.Combine(
            UiRoot(), "ViewModels", "Backup", "BackupAccessViewModel.cs"));

        foreach (var prompt in new[] { "PickFolder(", "AskNewPassword(", "AskExistingPassword(" })
        {
            var at = 0;
            while ((at = code.IndexOf(prompt, at + 1, StringComparison.Ordinal)) >= 0)
            {
                // Sahə elanı (`= SecretInputWindow...`) və ya dəyişən təyinatı deyil, çağırış.
                var lineStart = code.LastIndexOf('\n', at);
                var line = code[(lineStart + 1)..code.IndexOf('\n', at)];
                if (line.Contains("internal Func", StringComparison.Ordinal)) continue;

                var tryAt = code.LastIndexOf("try", at, StringComparison.Ordinal);
                var methodAt = code.LastIndexOf("private async Task", at, StringComparison.Ordinal);
                Assert.True(tryAt > methodAt,
                    $"`{prompt}` try blokundan KƏNARDA çağırılır — istisna AsyncRelayCommand vasitəsilə prosesi öldürər.");
            }
        }
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private static string HelperPath()
        => Path.Combine(UiRoot(), "Services", "WindowOwnerHelper.cs");

    private static System.Collections.Generic.IEnumerable<string> SourceFiles()
        => Directory.EnumerateFiles(UiRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !f.EndsWith("WindowOwnerHelper.cs", StringComparison.Ordinal));

    /// <summary>Şərhlər çıxarılır — qaydanın izahı qadağan olunmuş naxışı sitat gətirir.</summary>
    private static string WithoutComments(string path)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        text = Regex.Replace(text, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(text, @"//[^\r\n]*", string.Empty);
    }

    private static string Rel(string full) => Path.GetRelativePath(UiRoot(), full);

    private static string UiRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "App.xaml.cs")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI");
    }
}
