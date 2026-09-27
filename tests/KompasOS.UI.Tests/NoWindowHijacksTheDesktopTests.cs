using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// HEÇ BİR PƏNCƏRƏ MAŞINI ƏLƏ KEÇİRMİR.
///
/// <para>
/// <b>Mənşəyi:</b> köhnə kiosk pəncərəsi (<c>KioskWindow.xaml</c>, 2026-09-27-də terminal
/// rejimi ilə birlikdə SİLİNDİ) <c>Topmost="True"</c>, <c>ShowInTaskbar="False"</c>,
/// çərçivəsiz və maksimallaşdırılmış idi, üstəlik bağlanmanı ləğv edirdi. Kodda heç bir OS
/// hook-u yox idi — Task Manager ƏSLİNDƏ açılırdı, sadəcə həmişə-üstdə pəncərənin ALTINDA
/// qalırdı. İstifadəçi üçün bu, donmuş kompüterdən fərqlənmirdi.
/// </para>
///
/// <para>
/// <b>Niyə qayda pəncərə silindikdən sonra da qalır:</b> tətbiq səviyyəsində <c>Topmost</c>
/// Ctrl+Alt+Del və Ctrl+Shift+Esc-i BLOKLAYA bilmir — yalnız nəticəsini gizlədir; yəni heç
/// bir təhlükəsizlik vermir, maşını sınıq göstərir. Qüsur sinfi tək pəncərəyə aid deyildi və
/// növbəti dəfə istənilən modal-da təkrarlana bilər. Həqiqi kiosk kilidi lazım olsa, o, OS
/// səviyyəsindədir (Windows Assigned Access / Shell Launcher).
/// </para>
/// </summary>
public sealed class NoWindowHijacksTheDesktopTests
{
    /// <summary>Bütün UI layihəsində HEÇ BİR pəncərə özünü «həmişə üstdə» elan etmir.</summary>
    [Fact]
    public void No_window_in_the_ui_declares_itself_always_on_top()
    {
        var offenders = new List<string>();

        foreach (var file in SourceFiles("*.xaml"))
            if (Regex.IsMatch(WithoutComments(file, xml: true), @"Topmost\s*=\s*""True""", RegexOptions.IgnoreCase))
                offenders.Add(Rel(file));

        foreach (var file in SourceFiles("*.cs"))
            if (Regex.IsMatch(WithoutComments(file, xml: false), @"\bTopmost\s*=\s*true\b"))
                offenders.Add(Rel(file));

        Assert.True(
            offenders.Count == 0,
            "Bu fayllar pəncərəni «həmişə üstdə» edir — Task Manager onların ALTINDA açılır "
            + "və maşın donmuş görünür:" + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private static IEnumerable<string> SourceFiles(string pattern)
        => Directory.EnumerateFiles(UiSourceRoot(), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static string Rel(string full)
        => Path.GetRelativePath(UiSourceRoot(), full);

    /// <summary>
    /// Şərhlər çıxarılır: qaydanın NİYƏ qoyulduğunu izah edən şərhlər məhz həmin
    /// atributu sitat gətirir («<c>Topmost="True"</c> silindi, çünki…»). Xam mətn üzərində
    /// axtarış öz sənədini pozuntu sayardı.
    /// </summary>
    private static string WithoutComments(string file, bool xml)
    {
        var text = File.ReadAllText(file, Encoding.UTF8);
        if (xml)
            return Regex.Replace(text, @"<!--.*?-->", string.Empty, RegexOptions.Singleline);

        text = Regex.Replace(text, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(text, @"//[^\r\n]*", string.Empty);
    }

    private static string UiSourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "App.xaml.cs")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI");
    }
}
