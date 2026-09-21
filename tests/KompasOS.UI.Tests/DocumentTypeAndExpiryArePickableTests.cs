using System;
using System.IO;
using System.Linq;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// «İŞÇİ SƏNƏDLƏRİNDƏ NÖV SEÇƏ BİLMİRƏM, VAXT SEÇƏ BİLMİRƏM» — mənbə-yoxlaması.
///
/// <para>
/// <b>Nə sınmışdı, hərfi-hərfinə:</b>
/// <list type="number">
///   <item>Növ <c>ReasonInputWindow.Prompt("Sənəd növü", …)</c> ilə SƏRBƏST MƏTN olaraq
///         soruşulurdu — açılan siyahı yox idi.</item>
///   <item><c>_docs.AddAsync(… expiryDate: null …)</c> — bitmə tarixi HARDCODE <c>null</c>
///         idi. İstifadəçinin onu təyin etməsi üçün heç bir yol yox idi, sonradan
///         dəyişmək üçün də: <c>ToggleBlocking</c> mövcud (yəni həmişə null) tarixi
///         geri ötürürdü.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Niyə mənbə-yoxlaması, davranış testi deyil:</b> qüsur WPF modal dialoqundadır —
/// <c>ShowDialog()</c> başsız test qoşucusunda işləmir. Bu testlərin tutduğu şey
/// reqressiyadır: kimsə dropdown-u sərbəst mətnə qaytarsa və ya <c>expiryDate: null</c>
/// yazsa, qapı bağlanır. Eyni naxış <c>NoNativeMessageBoxTests</c>-dədir.
/// </para>
/// </summary>
public class DocumentTypeAndExpiryArePickableTests
{
    private static string ViewModelSource()
        => File.ReadAllText(Path.Combine(
            RepoRoot(), "src", "KompasOS.UI", "ViewModels", "Documents", "EmployeeDocumentsViewModel.cs"));

    /// <summary>
    /// Mənbə, ŞƏRH sətirləri çıxarılmış halda.
    ///
    /// <para>
    /// Lazımdır, çünki bu düzəlişin şərhi qüsuru <b>sitat gətirir</b>
    /// («əvvəl <c>expiryDate: null</c> hardcode idi») — xam mətndə axtarsaq, test öz
    /// izahatını qüsur kimi tutardı. Layihənin qaydası şərhin NİYƏ-ni izah etməsidir,
    /// yəni belə sitatlar qaçılmazdır; ona görə qapı KODA baxır, mətnə yox.
    /// </para>
    /// </summary>
    private static string ViewModelCodeWithoutComments()
        => string.Join('\n', ViewModelSource()
            .Split('\n')
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    /// <summary>Növ kataloqdan gəlir — seçim dialoqu işlədilir.</summary>
    [Fact]
    public void The_document_type_is_chosen_from_the_catalog()
    {
        var src = ViewModelSource();
        Assert.Contains("ChoiceInputWindow.Prompt", src, StringComparison.Ordinal);
        Assert.Contains("EmployeeDocumentTypeCatalog.All", src, StringComparison.Ordinal);
    }

    /// <summary>
    /// Kataloqda olmayan növ üçün «Digər» yolu QALIR — kataloq məhdudiyyət deyil,
    /// təklifdir. Bu olmasa müştəriyə xas sənəd növü proqram yeniləməsini gözləyərdi.
    /// </summary>
    [Fact]
    public void A_free_text_escape_hatch_still_exists()
    {
        Assert.Contains("EmployeeDocumentTypeCatalog.OtherCode", ViewModelSource(), StringComparison.Ordinal);
    }

    /// <summary><b>ƏSAS QAPI:</b> bitmə tarixi artıq hardcode deyil.</summary>
    [Fact]
    public void The_expiry_date_is_no_longer_hardcoded_to_null()
    {
        Assert.DoesNotContain(
            "expiryDate: null", ViewModelCodeWithoutComments(), StringComparison.Ordinal);
        Assert.Contains("DateInputWindow.Prompt", ViewModelSource(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Mövcud sənədin müddəti də dəyişdirilə bilir. Yalnız əlavə anında soruşulsaydı,
    /// səhv daxil edilmiş tarix yalnız sətri deaktiv etməklə düzəldilərdi — halbuki
    /// müqavilə uzadılması normal kadr əməliyyatıdır.
    /// </summary>
    [Fact]
    public void An_existing_document_expiry_can_be_changed()
    {
        Assert.Contains("private async Task ChangeExpiry(", ViewModelSource(), StringComparison.Ordinal);
    }

    /// <summary>Ekranda xam kod («MUQAVILE») deyil, insan dilində ad göstərilir.</summary>
    [Fact]
    public void The_grid_shows_the_human_readable_label()
    {
        var xaml = File.ReadAllText(Path.Combine(
            RepoRoot(), "src", "KompasOS.UI", "Views", "Documents", "EmployeeDocumentsView.xaml"));
        Assert.Contains("{Binding DocTypeLabel}", xaml, StringComparison.Ordinal);
    }

    /// <summary>
    /// Tək tarix dialoqu «hələ seçməmişəm» ilə «müddətsiz»i AYIRD edir. Biri digərinə
    /// qarışsaydı, boş dialoqda «Təsdiqlə» açıq qalar və istifadəçi bilmədən müddətsiz
    /// sənəd yaradardı.
    /// </summary>
    [Fact]
    public void The_single_date_dialog_separates_no_date_from_not_chosen_yet()
    {
        var src = File.ReadAllText(Path.Combine(
            RepoRoot(), "src", "KompasOS.UI", "Views", "Shared", "DateInputWindow.xaml.cs"));
        Assert.Contains("record DateChoice(DateOnly? Date)", src, StringComparison.Ordinal);
        Assert.Contains("NoDateCheck", src, StringComparison.Ordinal);
    }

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
