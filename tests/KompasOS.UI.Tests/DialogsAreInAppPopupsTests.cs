using System;
using System.IO;
using System.Linq;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// DİALOQLAR — «proqram içində popup, əlavə bir Windows ekranı yox».
///
/// <para>
/// <b>Necə sındı (iki addımda, ikisi də mənim düzəlişim):</b>
/// <list type="number">
///   <item>Mətn «yayılmış» görünürdü. Səbəb ölçüldü: 14 pəncərədən 14-ü
///         <c>AllowsTransparency="True"</c> idi və WPF bu halda ClearType-ı TAMAMİLƏ
///         söndürür. Şəffaflıq götürüldü — mətn kəskinləşdi.</item>
///   <item>Lakin opaq pəncərəyə <c>WindowStyle="SingleBorderWindow"</c> verilmişdi, yəni
///         hər dialoq NATIVE BAŞLIQ ZOLAĞI ilə açılmağa başladı — istifadəçinin sözü ilə
///         «əlavə bir Windows ekranı». Dialoq proqramın İÇİNDƏ popup kimi görünməlidir.</item>
/// </list>
/// </para>
///
/// <para>
/// Düzgün birləşmə <c>WindowStyle="None"</c> + <c>AllowsTransparency="False"</c>-dır:
/// çərçivə yoxdur (popup görünüşü) və ClearType işləyir (kəskin mətn). Bu testlər məhz
/// həmin cütlüyü qoruyur — biri geri qayıtsa, digəri sükutla pozulardı.
/// </para>
/// </summary>
public class DialogsAreInAppPopupsTests
{
    /// <summary>
    /// Proqram içi dialoqlar. <c>MainWindow</c> və <c>MasterLicensePanelHostWindow</c>
    /// QƏSDƏN kənardadır: onlar əsl tətbiq pəncərələridir, popup deyil.
    /// <c>SplashWindow</c> da kənardadır — açılış ekranı şəffafdır və qısa ömürlüdür.
    /// </summary>
    public static TheoryData<string> Dialogs() => new()
    {
        @"Views\Shared\ReasonInputWindow.xaml",
        @"Views\Shared\ChoiceInputWindow.xaml",
        @"Views\Shared\DateInputWindow.xaml",
        @"Views\Shared\DateRangeInputWindow.xaml",
        @"Views\Shared\SecretInputWindow.xaml",
        @"Views\Shared\DualControlWindow.xaml",
        @"Views\Shared\ReauthWindow.xaml",
        @"Views\Shared\ChangePasswordWindow.xaml",
        @"Views\Shared\HelpPopupWindow.xaml",
        @"Views\Shared\KompasDialog.xaml",
        @"Views\Employees\EmployeeEditWindow.xaml",
        @"Views\Tasks\TaskCreateWindow.xaml",
    };

    /// <summary><b>ƏSAS QAPI 1:</b> native başlıq zolağı yoxdur — bu, popup-dır.</summary>
    [Theory]
    [MemberData(nameof(Dialogs))]
    public void A_dialog_has_no_native_window_chrome(string relativePath)
    {
        var xaml = Read(relativePath);
        Assert.Contains("WindowStyle=\"None\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "WindowStyle=\"SingleBorderWindow\"", Markup(relativePath), StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>ƏSAS QAPI 2:</b> şəffaflıq YOXDUR. Şəffaf pəncərədə WPF ClearType-ı söndürür
    /// və bütün mətn boz-antialias olur — istifadəçinin «hər şey piksel pikseldir»
    /// qeydinin ölçülmüş səbəbi məhz bu idi.
    /// </summary>
    [Theory]
    [MemberData(nameof(Dialogs))]
    public void A_dialog_never_turns_cleartype_off(string relativePath)
    {
        Assert.DoesNotContain(
            "AllowsTransparency=\"True\"", Markup(relativePath), StringComparison.Ordinal);
    }

    /// <summary>
    /// Pəncərə məzmuna görə ölçülür. Sabit <c>Width/Height</c> qalsaydı, çərçivəsiz
    /// pəncərədə kartın ətrafında boş fon zolağı görünərdi (əvvəl məhz belə idi və
    /// orada qara scrim çəkilirdi).
    /// </summary>
    [Theory]
    [MemberData(nameof(Dialogs))]
    public void A_dialog_is_sized_to_its_content(string relativePath)
        => Assert.Contains(
            "SizeToContent=\"WidthAndHeight\"", Read(relativePath), StringComparison.Ordinal);

    /// <summary>
    /// <b>ƏSAS QAPI 3:</b> Esc ilə bağlanır. Çərçivə götürüləndə «X» düyməsi də getdi,
    /// kənara klikləmə isə artıq mümkün deyil — Esc olmasa dialoqun yeganə çıxışı
    /// «Ləğv et» düyməsi olardı.
    /// </summary>
    [Theory]
    [MemberData(nameof(Dialogs))]
    public void A_dialog_can_be_dismissed_with_escape(string relativePath)
    {
        var codeBehind = Read(relativePath + ".cs");
        var hasOverride = codeBehind.Contains("OnPreviewKeyDown", StringComparison.Ordinal);
        var hasCancelButton = Read(relativePath).Contains("IsCancel=\"True\"", StringComparison.Ordinal);
        Assert.True(hasOverride || hasCancelButton,
            $"{relativePath}: nə Esc handler-i, nə də IsCancel düyməsi var.");
    }

    /// <summary>
    /// Kölgə effekti çərçivəsiz opaq pəncərədə KƏNARDA KƏSİLİR və qara ləkə buraxır —
    /// ona görə kartdan götürülüb. Kənarı indi 1px sərhəd verir.
    /// </summary>
    [Theory]
    [MemberData(nameof(Dialogs))]
    public void A_dialog_does_not_clip_a_drop_shadow_at_its_own_edge(string relativePath)
        => Assert.DoesNotContain(
            "Effect=\"{DynamicResource Shadow.Xl}\"", Markup(relativePath), StringComparison.Ordinal);

    /// <summary>
    /// XAML, ŞƏRHLƏRİ çıxarılmış halda.
    ///
    /// <para>
    /// Lazımdır, çünki bu düzəlişin şərhi qüsuru <b>sitat gətirir</b>
    /// («<c>AllowsTransparency="True"</c> ClearType-ı söndürür»). Xam mətndə axtarsaq,
    /// qapı öz izahatını qüsur kimi tutardı. Layihənin qaydası şərhin NİYƏ-ni izah
    /// etməsidir, yəni belə sitatlar qaçılmazdır — ona görə yoxlama MARKUP-a baxır.
    /// </para>
    /// </summary>
    private static string Markup(string relativePath)
        => System.Text.RegularExpressions.Regex.Replace(
            Read(relativePath), "<!--.*?-->", string.Empty,
            System.Text.RegularExpressions.RegexOptions.Singleline);

    private static string Read(string relativePath)
        => File.ReadAllText(Path.Combine(
            new[] { RepoRoot(), "src", "KompasOS.UI" }
                .Concat(relativePath.Split('\\'))
                .ToArray()));

    /// <summary>Test bin qovluğundan repo kökünə qalxır — sabit yol CI-də tapılmazdı.</summary>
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
