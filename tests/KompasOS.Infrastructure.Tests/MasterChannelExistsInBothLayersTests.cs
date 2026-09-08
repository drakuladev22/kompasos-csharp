using System;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// STRUKTUR QAPISI — vendor (Master) kanalı HƏR İKİ qatda mövcuddur.
///
/// <para>
/// CLAUDE.md §5: «Hər qayda İKİ yerdədir — kodda və DB-də. Birini dəyişəndə DİGƏRİ də
/// dəyişməlidir.» Master kanalı məhz belə bir qaydadır:
/// </para>
/// <list type="number">
///   <item><b>Kod qatı:</b> <c>TenantScopedNpgsqlSession</c> Root scope üçün
///         <c>app.is_master='true'</c> GUC-unu qurur;</item>
///   <item><b>DB qatı:</b> <c>tenant_isolation</c> policy-ləri
///         <c>OR public.current_is_master()</c> qolunu daşıyır.</item>
/// </list>
///
/// <para>
/// <b>Nə sınmışdı:</b> yalnız BİRİNCİ qat mövcud idi. Kod GUC-u yazırdı, köməkçi funksiya
/// (<c>public.current_is_master()</c>) da vardı, sənəd (<c>docs/DATABASE_RLS_SETUP.md</c>)
/// policy formasını açıq təyin edirdi — LAKİN canlı sxemdən generasiya olunmuş
/// <c>00-base-schema.sql</c>-dəki 104 policy-nin HEÇ BİRİNDƏ həmin qol yox idi.
/// </para>
///
/// <para>
/// <b>Nəticə SÜKUTLA baş verirdi:</b> Root scope-da <c>app.tenant_id</c> boşdur →
/// <c>current_tenant_id()</c> NULL qaytarır → <c>tenant_id = NULL</c> ifadəsi NULL verir →
/// RLS sətri buraxmır. Yəni Root ilə açılan HƏR sorğu SIFIR sətir görürdü: 1C sinxronu,
/// istisna kəşfi, ödəniş xatırlatmaları, gecə işləri və vendor telemetriyası «işləyir»,
/// amma heç nə etmir. Heç bir xəta atılmadığı üçün jurnalda da görünmürdü.
/// </para>
///
/// <para>
/// <b>Niyə mətn skanı kifayətdir:</b> hər iki qat repodadır (kod + miqrasiya faylları),
/// ona görə uyğunsuzluğu tapmaq üçün DB bağlantısı lazım deyil — test bağlantısız CI-də də
/// işləyir.
/// </para>
/// </summary>
public sealed class MasterChannelExistsInBothLayersTests
{
    [Fact]
    public void Kod_qatı_master_GUC_unu_qurur()
    {
        var session = File.ReadAllText(
            Path.Combine(RepoRoot(), "src", "KompasOS.Infrastructure", "Database",
                         "TenantScopedNpgsqlSession.cs"),
            Encoding.UTF8);

        Assert.Contains("app.is_master", session, StringComparison.Ordinal);
        Assert.Contains("'true'", session, StringComparison.Ordinal);
    }

    [Fact]
    public void DB_qatı_master_qolunu_daşıyır()
    {
        var migrations = Directory
            .EnumerateFiles(MigrationsRoot(), "*.sql")
            .Select(f => File.ReadAllText(f, Encoding.UTF8))
            .ToList();

        Assert.True(migrations.Count > 0, "Miqrasiya faylı tapılmadı — skan sınmış ola bilər.");

        // Köməkçi funksiya təyin olunub?
        Assert.True(
            migrations.Any(m => m.Contains("FUNCTION public.current_is_master", StringComparison.Ordinal)),
            "public.current_is_master() heç bir miqrasiyada təyin olunmayıb — "
            + "master kanalının DB yarısı ümumiyyətlə yoxdur.");

        // Tenant policy-lərinə TƏTBİQ olunub?
        //
        // Şərt QƏSDƏN «hər hansı miqrasiyada»dır, «baza sxemində» DEYİL: CLAUDE.md §7-yə
        // görə `00-base-schema.sql` ƏL İLƏ redaktə edilmir (generatorla yenidən qurulur),
        // ona görə düzəliş ayrıca miqrasiya faylı ilə gəlir.
        var appliedToPolicies = migrations.Any(m =>
            m.Contains("current_is_master", StringComparison.Ordinal)
            && m.Contains("tenant_isolation", StringComparison.Ordinal));

        Assert.True(
            appliedToPolicies,
            "Heç bir miqrasiya `tenant_isolation` policy-lərinə `OR public.current_is_master()` "
            + "qolunu əlavə etmir. Kod `app.is_master` GUC-unu qurur, DB isə ona BAXMIR — "
            + "yəni Root (vendor) sessiyası RLS-li hər cədvəldə SIFIR sətir görür və bu, "
            + "heç bir xəta vermədən baş verir. Bax: docs/DATABASE_RLS_SETUP.md sətir 104-105.");
    }

    private static string MigrationsRoot() =>
        Path.Combine(RepoRoot(), "installer", "migrations");

    /// <summary>Test bin qovluğundan repo kökünə qalxır — sabit yol CI-də tapılmazdı.</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !File.Exists(Path.Combine(dir.FullName, "installer", "migrations", "00-base-schema.sql")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
