using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using KompasOS.UI.Services;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// KIOSK MAŞINI ƏLƏ KEÇİRMİR.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>KioskWindow.xaml</c> dörd xüsusiyyəti eyni anda sabit yazırdı —
/// <c>Topmost="True"</c>, <c>ShowInTaskbar="False"</c>, <c>WindowStyle="None"</c> və
/// <c>WindowState="Maximized"</c> — üstəlik <c>OnClosing</c> hər bağlanmanı ləğv edirdi.
/// Kodda HEÇ BİR OS hook-u yoxdur (<c>SetWindowsHookEx</c>, <c>RegisterHotKey</c>,
/// <c>SetForegroundWindow</c> — heç biri), yəni Task Manager ƏSLİNDƏ açılırdı: sadəcə
/// həmişə-üstdə kioskun ALTINDA qalırdı. Taskbar düyməsi yox, başlıq zolağı yox,
/// Alt+F4 ləğv — istifadəçi üçün bu, donmuş kompüterdən fərqlənmirdi.
/// </para>
///
/// <para>
/// <b>Niyə bu davranış heç vaxt düzgün deyildi:</b> tətbiq səviyyəsində <c>Topmost</c>
/// Ctrl+Alt+Del və ya Ctrl+Shift+Esc-i BLOKLAYA bilmir — yalnız nəticəsini GİZLƏDİR.
/// Yəni kilid təhlükəsizlik qazandırmır, sadəcə maşını sınıq göstərir. Həqiqi kiosk
/// kilidi əməliyyat sistemi səviyyəsindədir (Windows Assigned Access / Shell Launcher),
/// tətbiq pəncərəsinin bayrağı deyil.
/// </para>
///
/// <para>
/// <b>Qorunan zəmanət:</b> işçinin kioskdan çıxa bilməməsi QALIR — mağaza terminalı
/// rejimi hələ də çərçivəsizdir və bağlanması Ctrl+Shift+Q ilə məhdudlaşır. Dəyişən
/// yalnız budur: əməliyyat sistemi əlçatan qalır.
/// </para>
/// </summary>
public sealed class KioskDoesNotHijackTheDesktopTests
{
    /// <summary>
    /// Bütün UI layihəsində HEÇ BİR pəncərə özünü «həmişə üstdə» elan etmir.
    ///
    /// <para>
    /// Yoxlama kiosk fayllarına DEYİL, bütün qovluğa baxır: qüsur sinfi tək pəncərəyə
    /// aid deyildi və növbəti dəfə başqa modal-da təkrarlanardı.
    /// </para>
    /// </summary>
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

    /// <summary>
    /// Kiosk pəncərəsinin taskbar düyməsi VAR — geri qayıtmağın yeganə yolu odur.
    /// Başlıq zolağı olmayan pəncərədə taskbar düyməsi də söndürülsəydi, pəncərə
    /// istifadəçi üçün əlçatmaz olardı (məhz belə idi).
    /// </summary>
    [Fact]
    public void The_kiosk_window_keeps_its_taskbar_button()
    {
        var xaml = File.ReadAllText(
            Path.Combine(UiSourceRoot(), "Views", "Kiosk", "KioskWindow.xaml"), Encoding.UTF8);

        Assert.DoesNotContain("ShowInTaskbar=\"False\"", xaml, StringComparison.OrdinalIgnoreCase);
        Assert.True(KioskChrome.For(KioskChromeMode.Terminal).ShowInTaskbar);
        Assert.True(KioskChrome.For(KioskChromeMode.Windowed).ShowInTaskbar);
    }

    /// <summary>
    /// Proqramın içindən açılan kiosk ADİ pəncərədir: başlıq zolağı, minimize/close
    /// düymələri var və bağlanması bloklanmır. Admin öz kompüterində düyməyə basanda
    /// gizli qısayol öyrənməyə məcbur qalmamalıdır.
    /// </summary>
    [Fact]
    public void The_kiosk_opened_from_inside_the_app_is_an_ordinary_window()
    {
        var chrome = KioskChrome.For(KioskChromeMode.Windowed);

        Assert.Equal(WindowStyle.SingleBorderWindow, chrome.WindowStyle);
        Assert.Equal(ResizeMode.CanResize, chrome.ResizeMode);
        Assert.True(chrome.ShowInTaskbar);
        Assert.False(chrome.BlockClose);
    }

    /// <summary>
    /// Mağaza terminalında işçi kioskdan ÇIXA BİLMİR — bu zəmanət POZULMUR.
    /// Çərçivə yoxdur, bağlanma bloklanır; dəyişən yalnız OS-in əlçatanlığıdır.
    /// </summary>
    [Fact]
    public void The_dedicated_terminal_still_refuses_to_close_for_a_worker()
    {
        var chrome = KioskChrome.For(KioskChromeMode.Terminal);

        Assert.Equal(WindowStyle.None, chrome.WindowStyle);
        Assert.Equal(ResizeMode.NoResize, chrome.ResizeMode);
        Assert.True(chrome.BlockClose);
        Assert.True(chrome.ShowInTaskbar);
    }

    /// <summary>
    /// Rejimi seçən YEGANƏ siqnal `--kiosk` bayrağıdır: maşının xüsusi terminal olub
    /// olmaması tenant parametri deyil, HƏMİN maşının qərarıdır — `system_limits`-ə
    /// yazılsaydı CEO-nun kompüteri də kilidlənərdi.
    /// </summary>
    [Theory]
    [InlineData(new string[0], KioskChromeMode.Windowed)]
    [InlineData(new[] { "--onboard-config" }, KioskChromeMode.Windowed)]
    [InlineData(new[] { "--kiosk" }, KioskChromeMode.Terminal)]
    [InlineData(new[] { @"C:\Program Files\KompasOS\KompasOS.UI.exe", "--kiosk" }, KioskChromeMode.Terminal)]
    public void The_terminal_mode_comes_only_from_the_command_line(string[] args, KioskChromeMode expected)
        => Assert.Equal(expected, KioskChrome.ModeFromArgs(args));

    /// <summary>Arqument verilməsə (null) rejim adi pəncərədir — fail-open DEYİL, fail-safe.</summary>
    [Fact]
    public void A_missing_argument_list_never_locks_the_machine()
        => Assert.Equal(KioskChromeMode.Windowed, KioskChrome.ModeFromArgs(null));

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
