using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// ƏMƏLİYYAT KATALOQLARI SEED-i — «növbə matrisi işləmir».
///
/// <para>
/// <b>Nə sınmışdı:</b> matrisdə işçi görünürdü, lakin nə iş günü, nə istirahət günü
/// təyin oluna bilmirdi. Ekran/ViewModel/use-case TAM idi — qüsur DATADAYDI. Canlı
/// bazada tenant konteksti qurulmuş halda ölçüldü: <c>work_modes = 0</c>,
/// <c>leave_types = 0</c>, tenant-a aid <c>positions = 0</c>. «İŞ GÜNÜ» düyməsi
/// seçiləcək rejim olmadığı üçün HƏMİŞƏ «Əvvəlcə iş rejimi seçin» atırdı.
/// </para>
///
/// <para>
/// <b>Kök səbəb:</b> <c>kompasos.seed_tenant_defaults(uuid)</c> məhz bunun üçün
/// yazılmışdı, LAKİN onu çağıran heç kim yox idi — <c>license_tenants</c> üzərindəki
/// 44 seed trigger-inin heç birində, <c>src/</c> ağacında da sıfır çağırış.
/// <c>work_modes</c> isə həmin funksiyada ÜMUMİYYƏTLƏ yox idi.
/// </para>
///
/// <para>
/// Bu testlər <c>016-seed-operational-catalogs.sql</c>-in həmin üç zəmanətini
/// qoruyur: funksiya köhnə seed-i çağırır, iş rejimləri əlavə edir, və YENİ tenant
/// üçün trigger qoşulur ki, eyni boşluq bir daha yaranmasın.
/// </para>
/// </summary>
public sealed class OperationalCatalogSeedMigrationTests
{
    /// <summary>
    /// Köhnə seed funksiyası TƏKRAR YAZILMIR, ÇAĞIRILIR. İki nüsxə saxlansaydı
    /// zamanla sürüşərdilər — məsələn `leave_types` bir yerdə dəyişib digərində qalardı.
    /// </summary>
    [Fact]
    public void The_migration_reuses_the_existing_tenant_defaults_seeder()
        => Assert.Contains("PERFORM kompasos.seed_tenant_defaults(p_tenant_id)", SeedText(), StringComparison.Ordinal);

    /// <summary><b>ƏSAS QAPI:</b> iş rejimləri seed olunur — matrisin işləməsi buna bağlıdır.</summary>
    [Fact]
    public void Work_modes_are_seeded()
    {
        var sql = SeedText();
        Assert.Contains("INSERT INTO kompasos.work_modes", sql, StringComparison.Ordinal);
        Assert.Contains("Səhər növbəsi", sql, StringComparison.Ordinal);
        Assert.Contains("Axşam növbəsi", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ən azı iki rejim lazımdır: bir dənə olsaydı «rejim seçimi» anlayışı mənasız
    /// olar və matris sadəcə «iş/istirahət» açarına çevrilərdi.
    /// </summary>
    [Fact]
    public void At_least_two_work_modes_are_offered()
    {
        var rows = Regex.Matches(SeedText(), @"\(p_tenant_id,\s*'[^']+',\s*TIME '");
        Assert.True(rows.Count >= 2, $"yalnız {rows.Count} iş rejimi tapıldı");
    }

    /// <summary>
    /// Gecəyə keçən növbə <c>is_overnight = TRUE</c> ilə yazılır. Yanlış olsaydı
    /// 16:00→00:00 növbəsi «mənfi uzunluqlu» kimi hesablanardı.
    /// </summary>
    [Fact]
    public void An_overnight_shift_is_flagged_as_overnight()
        => Assert.Contains("TIME '16:00', TIME '00:00', TRUE", SeedText(), StringComparison.Ordinal);

    /// <summary>
    /// Təkrar icra müştərinin redaktə etdiyi sətri ƏVƏZ ETMİR. `work_modes` müştəri
    /// kataloqudur — seed onu «düzəltməyə» çalışsaydı, adı dəyişdirilmiş növbə hər
    /// miqrasiyada geri qayıdardı.
    /// </summary>
    [Fact]
    public void Re_running_the_seed_never_overwrites_customer_rows()
        => Assert.Contains("ON CONFLICT (tenant_id, name) DO NOTHING", SeedText(), StringComparison.Ordinal);

    /// <summary>Mövcud tenant-lar geriyə doldurulur — yoxsa yalnız yeni müştəri düzələrdi.</summary>
    [Fact]
    public void Existing_tenants_are_backfilled()
        => Assert.Contains(
            "SELECT kompasos.seed_operational_catalogs(t.tenant_id)", SeedText(), StringComparison.Ordinal);

    /// <summary>
    /// <b>Kök səbəbin qapısı:</b> yeni tenant üçün trigger VAR. Məhz bunun olmaması
    /// <c>seed_tenant_defaults</c>-i illərlə ölü kod kimi saxlamışdı.
    /// </summary>
    [Fact]
    public void New_tenants_get_the_catalogs_through_a_trigger()
    {
        var sql = SeedText();
        Assert.Contains("CREATE TRIGGER trg_seed_operational_catalogs", sql, StringComparison.Ordinal);
        Assert.Contains("AFTER INSERT ON kompasos.license_tenants", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Trigger yenidən yaradılmazdan əvvəl DROP edilir — PostgreSQL-də
    /// <c>CREATE TRIGGER IF NOT EXISTS</c> yoxdur, bu olmasa fayl ikinci dəfə
    /// icra olunanda partlayardı.
    /// </summary>
    [Fact]
    public void The_trigger_is_dropped_before_being_recreated()
        => Assert.Contains(
            "DROP TRIGGER IF EXISTS trg_seed_operational_catalogs", SeedText(), StringComparison.Ordinal);

    /// <summary>
    /// <c>search_path</c> bəndi MƏCBURİDİR (CLAUDE.md baza qapısı): funksiya
    /// <c>SECURITY</c> kontekstində çağırılanda axtarış yolu təsadüfi qalmamalıdır.
    /// </summary>
    [Fact]
    public void Every_function_pins_its_search_path()
    {
        var sql = SeedText();
        var functions = Regex.Matches(sql, @"CREATE OR REPLACE FUNCTION kompasos\.\w+");
        var pins = Regex.Matches(sql, @"SET search_path TO 'kompasos', 'public', 'pg_catalog'");
        Assert.Equal(functions.Count, pins.Count);
    }

    /// <summary>
    /// Pul məbləği UYDURULMUR: <c>fine_types.standard_amount</c> AZN-dir və səhv rəqəm
    /// sükutla işçilərə tətbiq olunardı. Cərimə növlərini müştəri özü yaradır.
    /// </summary>
    [Fact]
    public void Fine_types_are_deliberately_not_seeded()
        => Assert.DoesNotContain("INSERT INTO kompasos.fine_types", SeedText(), StringComparison.Ordinal);

    private static string SeedText()
        => File.ReadAllText(
            Path.Combine(RepoRoot(), "installer", "migrations", "016-seed-operational-catalogs.sql"),
            Encoding.UTF8);

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "installer", "migrations")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }
}
