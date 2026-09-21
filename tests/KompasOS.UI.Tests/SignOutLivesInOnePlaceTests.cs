using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using KompasOS.UI.ViewModels.Kiosk;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// SİSTEMDƏN ÇIXIŞIN BİR YERİ VAR — «Mənim günüm»də ÇIXIŞ DÜYMƏSİ YOXDUR.
///
/// <para>
/// <b>Nə sınmışdı (sahib bildirdi, 2026-09-22).</b> «Mənim günüm» ekranındakı «Çıxış»
/// basılırdı, login ekranı isə gəlmirdi. Səbəb: həmin düymə
/// <see cref="EmployeeHomeViewModel.LogoutRequested"/> hadisəsini atırdı,
/// <c>MyDayViewModel</c> isə onu tutub <c>ISessionLifecycle.EndAsync</c> çağırır və
/// qalanını <c>SessionEnded</c> hadisəsinə etibar edirdi. <c>SessionEnded</c> isə
/// YALNIZ taymaut və uzaqdan ləğv yollarında atılır — <c>UserSignOut</c>-da YOX.
/// Nəticə: serverdəki sessiya LƏĞV OLUNURDU, istifadəçi isə ekranda qalırdı.
/// Jurnalda <c>SESSION_REVOKED reason=UserSignOut</c> var, ardınca <c>SESSION_ENDED</c> yoxdur.
/// </para>
///
/// <para>
/// <b>Niyə düzəldilmədi, SİLİNDİ.</b> Sahibin qərarı: çıxış onsuz da naviqasiyadadır.
/// İki çıxış yolu iki ayrı koddan keçirdi (biri hadisə, biri <c>ShellViewModel</c>-in öz
/// kodu) və biri gec-tez digərindən geri qalırdı — bu, məhz baş verən idi.
/// </para>
///
/// <para>
/// <b>Kiosk İSTİSNADIR.</b> Terminalda yan menyu yoxdur, yəni altlıqdakı düymə PIN
/// ekranına qayıtmağın yeganə yoludur. Ona görə qapı «düyməni sil» demir —
/// «şəxsi kabinetdə gizlət, kioskda saxla» deyir.
/// </para>
///
/// <para>
/// <b>Niyə mətn skanı da var.</b> Düymə üç yerdən asılıdır: XAML-dakı
/// <c>Visibility</c> bağlantısı, ViewModel-dəki defolt və <c>MyDayViewModel</c>-in onu
/// söndürməsi. Üçündən biri düşsə düymə yenidən görünür, lakin heç bir istisna atılmır —
/// yəni davranış testi olmadan qüsur sükutla qayıdardı.
/// </para>
/// </summary>
public class SignOutLivesInOnePlaceTests
{
    /// <summary>Kiosk defoltu DƏYİŞMİR: terminalda çıxış düyməsi qalmalıdır.</summary>
    [Fact]
    public void Kiosk_keeps_the_footer_sign_out_button()
    {
        Assert.True(new EmployeeHomeViewModel().ShowLogoutInFooter);
    }

    /// <summary>Şəxsi kabinet onu söndürür.</summary>
    [Fact]
    public void The_personal_cabinet_switches_the_footer_sign_out_off()
    {
        var source = StripComments(Read(@"ViewModels\MyDay\MyDayViewModel.cs"));

        Assert.Matches(new Regex(@"Home\.ShowLogoutInFooter\s*=\s*false\s*;"), source);
    }

    /// <summary>
    /// Altlıqdakı düymənin görünüşü HƏMİN xassəyə bağlıdır. Bağlantı silinsə düymə
    /// hər iki ekranda görünərdi və ViewModel-dəki `false` heç nəyə təsir etməzdi.
    /// </summary>
    [Fact]
    public void The_footer_sign_out_button_is_bound_to_that_flag()
    {
        var xaml = StripXamlComments(Read(@"Views\Kiosk\EmployeeHomeView.xaml"));

        var button = Regex.Match(
            xaml,
            @"<Button[^>]*Command=""\{Binding LogoutCommand\}""(?<body>.*?)>",
            RegexOptions.Singleline);

        Assert.True(button.Success, "Altlıqdakı «Çıxış» düyməsi tapılmadı — naxış dəyişibsə qapı yenilənməlidir.");
        Assert.Contains("ShowLogoutInFooter", button.Groups["body"].Value, StringComparison.Ordinal);
    }

    /// <summary>
    /// Şəxsi kabinetdə ÇIXIŞ KODU QALMIR. Çatılmayan çıxış yolu saxlanılsaydı, növbəti
    /// oxuyan «çıxış iki yerdədir» sanardı — qüsurun özü də məhz belə yaranmışdı.
    /// </summary>
    [Fact]
    public void The_personal_cabinet_has_no_sign_out_code_left()
    {
        var source = StripComments(Read(@"ViewModels\MyDay\MyDayViewModel.cs"));

        Assert.DoesNotContain("LogoutRequested", source, StringComparison.Ordinal);
        Assert.DoesNotContain("LogoutAsync", source, StringComparison.Ordinal);
    }

    private static string Read(string relativePath)
        => File.ReadAllText(Path.Combine(
            new[] { RepoRoot(), "src", "KompasOS.UI" }
                .Concat(relativePath.Split('\\'))
                .ToArray()));

    private static string StripComments(string source)
    {
        source = Regex.Replace(source, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(source, @"//[^\n]*", string.Empty);
    }

    private static string StripXamlComments(string xaml)
        => Regex.Replace(xaml, "<!--.*?-->", string.Empty, RegexOptions.Singleline);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
