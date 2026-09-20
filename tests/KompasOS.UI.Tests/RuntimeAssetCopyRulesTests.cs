using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// `.exe`-NİN YANINDA OLMALI FAYLLAR HƏQİQƏTƏN ORAYA KÖÇÜRÜLÜR.
///
/// <para>
/// <b>Nə sınmışdı:</b> kod runtime-da <c>AppContext.BaseDirectory</c> altında qovluq
/// axtarır, fayllar isə mənbə ağacında (<c>src\KompasOS.UI\...</c>) yaşayır. Aralarında
/// kopyalama qaydası olmasa fayl DİSKDƏ VAR, amma proqram üçün YOXDUR.
/// </para>
///
/// <para>
/// Bu, layihədə İKİ dəfə baş verdi və hər ikisi diaqnozu çətin oldu, çünki səhv mesajı
/// «tapılmadı» deyirdi, istifadəçi isə faylı sənəddə göstərilən yerdə öz gözü ilə görürdü:
/// </para>
/// <list type="number">
/// <item><c>migrations\*.sql</c> — avtomatik sxem qurulması yalnız quraşdırılmış
/// nüsxədə işləyirdi, DEV build-da yox.</item>
/// <item><c>Assets\models\*.onnx</c> — üz tanıma «model yoxdur» deyirdi, halbuki
/// operator modelləri məhz deyilən qovluğa qoymuşdu.</item>
/// </list>
///
/// <para>
/// <b>Niyə mətn yoxlaması:</b> MSBuild glob-u qiymətləndirmə zamanı genişlənir; bu
/// fayllar repoda YOXDUR (biri ~300 MB, digəri operator tərəfindən tətbiq olunur), ona
/// görə «çıxışda var?» yoxlaması CI-də həmişə boş qalardı. Sınan şey QAYDANIN ÖZÜDÜR.
/// </para>
/// </summary>
public sealed class RuntimeAssetCopyRulesTests
{
    private static string Csproj() => File.ReadAllText(
        Path.Combine(RepoRoot(), "src", "KompasOS.UI", "KompasOS.UI.csproj"), Encoding.UTF8);

    [Fact]
    public void Onnx_modelleri_cixisa_kopyalanir()
    {
        var src = Csproj();

        Assert.Matches(new Regex(@"Include=""Assets\\models\\\*\.onnx""", RegexOptions.None), src);
        Assert.Contains("CopyToOutputDirectory", src, StringComparison.Ordinal);
    }

    [Fact]
    public void Onnx_modelleri_DLL_e_bundle_EDILMIR()
    {
        // `Resource` build action faylı DLL-in içinə yığır: ~300 MB şişmə, üstəlik
        // operator quraşdırılmış nüsxəyə model əlavə edə bilməzdi (yenidən build lazım
        // olardı). `None`+kopyalama qəsdən seçilib.
        var src = Csproj();

        Assert.DoesNotContain("<Resource Include=\"Assets\\models", src, StringComparison.Ordinal);
    }

    [Fact]
    public void Miqrasiya_fayllari_cixisa_kopyalanir()
    {
        var src = Csproj();

        Assert.Contains(@"installer\migrations\*.sql", src, StringComparison.Ordinal);
    }

    [Fact]
    public void Axtarilan_qovluq_adi_kopyalanan_qovluq_adi_ile_UYGUNDUR()
    {
        // Ən incə tələ: kopyalama qaydası var, amma `Link` başqa qovluğa göstərir.
        // Fayl çıxışa düşür, proqram isə yenə tapmır. İki tərəf BURADA tutuşdurulur.
        var app = File.ReadAllText(
            Path.Combine(RepoRoot(), "src", "KompasOS.UI", "App.xaml.cs"), Encoding.UTF8);

        // App.xaml.cs: Path.Combine(BaseDirectory, "Assets", "models")
        Assert.Matches(
            new Regex(@"Path\.Combine\(\s*AppDomain\.CurrentDomain\.BaseDirectory\s*,\s*""Assets""\s*,\s*""models""\s*\)"),
            app);

        // csproj: Link="Assets\models\..."
        Assert.Contains(@"Link=""Assets\models\", Csproj(), StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KompasOS.sln")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
