using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Başlıqdakı PROFİL düyməsinin fonu — hər dörd tərəfdən simmetrik olmalıdır.
///
/// <para>
/// <b>Tapılan səhv:</b> <c>Button.Icon.Square</c> stilində <c>Padding</c> setter-i VARDI,
/// şablon isə onu SÜKUTLA nəzərə almırdı — <c>Border</c>-də <c>Padding</c> üçün
/// <c>TemplateBinding</c> yox idi. Nəticədə istifadə yerində yazılan <c>Padding="6,0"</c>
/// heç bir təsir etmirdi: fon məzmuna tam yapışırdı və avatar (kvadrat) ilə mətnin
/// (dəyişkən en) yan-yana durduğu profil düyməsində bu, gözlə görünən asimmetriya verirdi.
/// </para>
///
/// <para>
/// «Xassə mövcuddur, amma işləmir» ən çətin tapılan səhv növüdür: kod düzgün OXUNUR,
/// kompilyator susur, yalnız piksel fərqi görünür.
/// </para>
///
/// <para>
/// <b>Yoxlama XAML mətnindəndir, render-dən deyil.</b> Səbəb: bu kontrolları
/// <c>Application</c> olmadan canlandırmaq bütün tema lüğət zəncirini doğru sıra ilə
/// qurmağı tələb edir və həmin quraşdırma testin ən kövrək hissəsinə çevrilir — yoxladığı
/// şeydən tez sınır. Reqressiyanın forması isə dəqiq bəllidir, ona görə birbaşa o
/// sətirlər kilidlənir.
/// </para>
/// </summary>
public class ProfileButtonSymmetryTests
{
    /// <summary>
    /// Şablon <c>Padding</c>-i HƏQİQƏTƏN ötürməlidir.
    ///
    /// <para>
    /// Yoxlama XAML MƏTNİNDƏNDİR, render-dən deyil. Səbəb praktikdir: stili test mühitində
    /// canlandırmaq üçün bütün tema lüğət zəncirini (<c>Radius.*</c> daxil) doğru sıra ilə
    /// qurmaq lazımdır və o quraşdırma testin ÖZÜNÜN kövrək hissəsinə çevrilir —
    /// yoxladığı şeydən daha tez sınır. Burada isə reqressiyanın dəqiq forması bəllidir:
    /// <c>TemplateBinding Padding</c> sətri şablondan çıxarılsa, <c>Padding</c> setter-i
    /// yenidən SÜKUTLA təsirsiz qalır. Məhz o sətri kilidləyirik.
    /// </para>
    /// </summary>
    [Fact]
    public void The_square_icon_button_template_applies_its_padding()
    {
        var xaml = File.ReadAllText(ButtonsThemePath());

        var style = Regex.Match(
            xaml,
            @"x:Key=""Button\.Icon\.Square""[\s\S]*?</Style>");
        Assert.True(style.Success, "`Button.Icon.Square` stili tapılmadı.");

        Assert.Contains("Padding=\"{TemplateBinding Padding}\"", style.Value);
    }

    /// <summary>
    /// Profil düyməsinin XAML-dakı dəyərləri: <c>Padding</c> hər iki oxda simmetrik olmalıdır.
    /// (Yuxarıdakı test şablonu yoxlayır; bu, konkret istifadə yerini yoxlayır.)
    /// </summary>
    [Fact]
    public void Profile_button_declares_symmetric_padding()
    {
        var xaml = File.ReadAllText(HeaderPath());
        var m = Regex.Match(xaml, @"x:Name=""ProfileButton""[\s\S]{0,400}?Padding=""(?<p>[^""]+)""");

        Assert.True(m.Success, "ProfileButton-un `Padding` atributu tapılmadı.");

        var parts = m.Groups["p"].Value.Split(',');
        Assert.True(parts.Length == 2 || parts.Length == 4,
            $"Gözlənilməz Padding formatı: «{m.Groups["p"].Value}»");

        if (parts.Length == 4)
        {
            Assert.Equal(parts[0].Trim(), parts[2].Trim());
            Assert.Equal(parts[1].Trim(), parts[3].Trim());
        }
    }

    /// <summary>
    /// Ad/rol mətni GİZLİ olanda da fon simmetrik qalmalıdır. Boşluq avatarın sağ
    /// margin-ində saxlanılsaydı, mətn gizlənəndə həmin boşluq sağda ARTIQ qalar və fon
    /// sürüşərdi. Ona görə boşluq mətnin SOLUNDADIR, avatarda deyil.
    /// </summary>
    [Fact]
    public void The_gap_between_avatar_and_text_lives_on_the_text_not_the_avatar()
    {
        var xaml = File.ReadAllText(HeaderPath());

        var avatar = Regex.Match(xaml, @"x:Name=""Avatar""[\s\S]{0,300}?/>");
        Assert.True(avatar.Success, "Avatar elementi tapılmadı.");
        Assert.DoesNotContain("Margin=", avatar.Value);

        var text = Regex.Match(xaml, @"x:Name=""UserTextBlock""[\s\S]{0,200}?Margin=""(?<m>[^""]+)""");
        Assert.True(text.Success, "UserTextBlock-un sol boşluğu tapılmadı.");
        Assert.StartsWith("10,", text.Groups["m"].Value);
    }

    // ------- helpers -------

    private static string HeaderPath()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "KompasOS.UI")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);

        return Path.Combine(dir!, "src", "KompasOS.UI", "Controls", "HaulixShell", "AppHeader.xaml");
    }

    private static string ButtonsThemePath()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "KompasOS.UI")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);

        return Path.Combine(dir!, "src", "KompasOS.UI", "Themes", "KompasButtons.xaml");
    }
}
