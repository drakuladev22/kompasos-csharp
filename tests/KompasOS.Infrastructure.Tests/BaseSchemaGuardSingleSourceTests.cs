using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// «BAZA SXEMİ YALNIZ BOŞ BAZADA» QAPISI TƏK YERDƏDİR VƏ HƏR İKİ YOL ONDAN KEÇİR.
///
/// <para>
/// <b>Nə sınmışdı:</b> qapı yalnız <c>OnboardingConfigService</c>-in içində, <c>private</c>
/// metod kimi vardı. Operator əmri <c>--apply-migrations</c> isə ondan TAMAMİLƏ kənarda
/// idi — doldurulmuş bazada <c>00-base-schema.sql</c>-i yenidən icra edirdi. Həmin fayl
/// 86 funksiyanı <c>CREATE OR REPLACE</c> edir və 104 policy-ni <c>DROP</c>/yenidən
/// yaradır: sətirlər itmir, lakin mövcud davranış sükutla baza vəziyyətinə qaytarılır.
/// </para>
/// <para>
/// <b>Bu, layihədə TƏKRARLANAN qüsur sinfidir</b> — eyni qayda iki yerdə, biri natamam.
/// Əvvəlki nümunələr: <c>SupabaseEmployeeDirectory</c>-nin öz sütun aşkarlaması (hamı
/// «Satıcı» görünürdü) və dörd ayrı <c>RoleCodeParser</c>. Test yığılmanı KİLİDLƏYİR.
/// </para>
/// </summary>
public class BaseSchemaGuardSingleSourceTests
{
    [Fact]
    public void Qərar_SqlMigrationRunner_də_PUBLIC_olaraq_yaşayır()
    {
        var t = typeof(SqlMigrationRunner);

        Assert.NotNull(t.GetMethod("IsSchemaEmptyAsync", BindingFlags.Public | BindingFlags.Instance));
        Assert.NotNull(t.GetMethod("BaseSchemaExclusionAsync", BindingFlags.Public | BindingFlags.Instance));
        Assert.Equal("00-base-schema.sql", SqlMigrationRunner.BaseSchemaFileName);
    }

    [Fact]
    public void OnboardingConfigService_öz_nüsxəsini_SAXLAMIR()
    {
        // Kök sınıq: `private async Task<bool> IsSchemaEmptyAsync(...)` məhz burada idi.
        var src = Read(@"src\KompasOS.Infrastructure\Security\OnboardingConfigService.cs");

        Assert.DoesNotContain("private async Task<bool> IsSchemaEmptyAsync", src, StringComparison.Ordinal);
        Assert.Contains("BaseSchemaExclusionAsync", src, StringComparison.Ordinal);
    }

    /// <summary>
    /// OPERATOR ƏMRİ DƏ QAPIDAN KEÇİR. Bu, düzəlişin əsl hədəfidir — həmin yol
    /// istisna olduğu üçün qüsur canlı bazada REAL olaraq baş verdi.
    /// </summary>
    [Fact]
    public void Apply_migrations_əmri_qapıdan_keçir()
    {
        var app = Read(@"src\KompasOS.UI\App.xaml.cs");

        // `--apply-migrations` blokunda istisna dəsti hesablanır və `ApplyAllAsync`-ə verilir.
        Assert.Contains("runner.BaseSchemaExclusionAsync()", app, StringComparison.Ordinal);
        Assert.Contains("runner.ApplyAllAsync(migrationsDir, default, exclude)", app, StringComparison.Ordinal);
    }

    /// <summary>
    /// Qapının həqiqətən lazım olduğunu SÜBUT edir: baza sxemi faylı doğrudan da
    /// funksiya/policy-ləri yenidən qurur. Fayl zərərsizləşsəydi bu test düşər və
    /// qapının hələ də lazım olub-olmadığı yenidən qiymətləndirilər.
    /// </summary>
    [Fact]
    public void Baza_sxemi_faylı_funksiya_və_policy_yenidən_qurur()
    {
        var sql = Read(@"installer\migrations\00-base-schema.sql");

        Assert.True(Count(sql, "CREATE OR REPLACE FUNCTION") > 50,
            "Baza sxemi funksiyaları yenidən qurmur — qapının əsaslandırması yenidən oxunmalıdır.");
        Assert.True(Count(sql, "DROP POLICY IF EXISTS") > 50,
            "Baza sxemi policy-ləri yenidən qurmur — qapının əsaslandırması yenidən oxunmalıdır.");
    }

    private static int Count(string haystack, string needle)
    {
        var n = 0;
        for (var i = haystack.IndexOf(needle, StringComparison.Ordinal); i >= 0;
             i = haystack.IndexOf(needle, i + needle.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(RepoRoot(), relative), Encoding.UTF8);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KompasOS.sln")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
