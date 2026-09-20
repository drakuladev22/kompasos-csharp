using System.IO;
using System.Text;
using KompasOS.UI.ViewModels.Stores;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// FİLİAL İŞÇİ SAYI FORMASI — «boş» ilə «0» EYNİ ŞEY DEYİL.
///
/// <para>
/// Bu fərq bütün funksiyanın oxudur: <b>boş</b> = «dəyişmə», <b>0</b> = «bu filialı
/// yoxlamadan çıxar». Boş qiymət <c>0</c> kimi qəbul edilsəydi, adı düzəltmək üçün açılan
/// forma yadda saxlananda işçi çatışmazlığı xəbərdarlığını SÜKUTLA söndürərdi — və heç kim
/// səbəbini bilməzdi.
/// </para>
/// </summary>
public class StoreStaffingFormTests
{
    [Fact]
    public void Boş_dəyər_DƏYİŞMƏ_deməkdir()
    {
        Assert.True(StoreManagementViewModel.TryParse("", out var v, out var err));
        Assert.Null(v);
        Assert.Equal(string.Empty, err);

        Assert.True(StoreManagementViewModel.TryParse("   ", out v, out _));
        Assert.Null(v);
    }

    [Fact]
    public void Sıfır_QANUNİ_dəyərdir()
    {
        Assert.True(StoreManagementViewModel.TryParse("0", out var v, out _));
        Assert.Equal(0, v);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("12", 12)]
    [InlineData("200", 200)]       // yuxarı sərhəd DAXİLDİR
    [InlineData(" 7 ", 7)]         // kənar boşluqlar
    public void Qanuni_rəqəmlər_qəbul_edilir(string raw, int expected)
    {
        Assert.True(StoreManagementViewModel.TryParse(raw, out var v, out _));
        Assert.Equal(expected, v);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("201")]
    [InlineData("1000")]
    public void Hədd_kənarı_RƏDD_edilir(string raw)
    {
        Assert.False(StoreManagementViewModel.TryParse(raw, out var v, out var err));
        Assert.Null(v);
        Assert.NotEqual(string.Empty, err);
    }

    [Theory]
    [InlineData("iki")]
    [InlineData("3.5")]
    [InlineData("3,5")]
    [InlineData("--")]
    public void Rəqəm_olmayan_mətn_SÜKUTLA_sıfıra_çevrilmir(string raw)
    {
        // Ən təhlükəli hal: «iki» yazılıb, sistem 0 qəbul edir və filial yoxlamadan çıxır.
        Assert.False(StoreManagementViewModel.TryParse(raw, out var v, out var err));
        Assert.Null(v);
        Assert.NotEqual(string.Empty, err);
    }

    /// <summary>
    /// Hədd ÜÇ yerdədir və üçü də eyni olmalıdır (CLAUDE.md §5): forma, repozitoriya və
    /// DB CHECK. Biri dəyişsə digərləri ya lazımsız dar, ya da təhlükəli geniş qalar.
    /// </summary>
    [Fact]
    public void Hədd_miqrasiyadakı_CHECK_ilə_eynidir()
    {
        var sql = File.ReadAllText(
            Path.Combine(RepoRoot(), "installer", "migrations", "011-store-staffing.sql"),
            Encoding.UTF8);

        Assert.Contains("required_staff_count BETWEEN 0 AND 200", sql, System.StringComparison.Ordinal);

        // Forma da eyni sərhədi tətbiq edir.
        Assert.True(StoreManagementViewModel.TryParse("200", out _, out _));
        Assert.False(StoreManagementViewModel.TryParse("201", out _, out _));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KompasOS.sln")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
