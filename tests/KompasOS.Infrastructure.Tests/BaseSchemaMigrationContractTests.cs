using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using KompasOS.Core.Domain.Auth;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <b>YENİ MÜŞTƏRİ QURAŞDIRMASININ MÜQAVİLƏSİ — <c>installer/migrations/00-base-schema.sql</c>.</b>
///
/// <para>
/// <b>Nə sınmışdı:</b> məhsulun ƏSAS sxemi heç bir artefaktda yox idi. Repoda yalnız ƏLAVƏ
/// miqrasiyalar (000–004) vardı və onlar cəmi 6 köməkçi cədvəl yaradırdı; <c>employees</c>,
/// <c>positions</c>, <c>stores</c>, <c>system_limits</c>, <c>audit_logs</c> və qalan ~100
/// cədvəl üçün HEÇ BİR <c>CREATE TABLE</c> yazılmamışdı. Praktiki nəticə: Setup.exe alan
/// müştərinin boş Supabase layihəsində proqram QURULA BİLMİRDİ — First-Run sihirbazı «DB seed
/// tam deyil» deyib dayanırdı, <c>--provision-tenant</c> isə «positions-da CEO kodu tapılmadı»
/// ilə düşürdü. Hər satış üçün baza ƏL İLƏ qurulmalı idi.
/// </para>
///
/// <para>
/// <b>Niyə bu test var:</b> baza sxemi 6000 sətirlik generasiya olunmuş fayldır və heç bir
/// kompilyator onu kodla tutuşdurmur. Sabah kod yeni bir <c>kompasos.X</c> cədvəlinə müraciət
/// etsə, yaxud yeni icazə flag-i əlavə olunsa, quraşdırma faylı SÜKUTLA geridə qalar və səhv
/// yalnız NÖVBƏTİ müştəridə — canlı bazada 42P01 kimi — üzə çıxar. Test həmin boşluğu offline
/// bağlayır.
/// </para>
///
/// <para>
/// <b>Əhatə dairəsi:</b> yalnız MƏTN səviyyəsi (fayl nə yaradır) — semantika deyil. Faylın
/// həqiqətən boş bazada işlədiyi ayrıca, əl ilə, təmiz PostgreSQL klasterində yoxlanılıb
/// (iki dəfə icra → eyni nəticə, 111 cədvəl / 86 funksiya / 110 siyasət).
/// </para>
/// </summary>
public class BaseSchemaMigrationContractTests
{
    private const string BaseSchemaFileName = "00-base-schema.sql";
    private const string LiveTablesFileName = "live-schema-tables.txt";

    private static string MigrationsDirectory()
    {
        var path = Path.Combine(TestPaths.RepoRoot, "installer", "migrations");
        Assert.True(Directory.Exists(path), $"Miqrasiya qovluğu tapılmadı: {path}");
        return path;
    }

    private static string BaseSchemaSql() =>
        File.ReadAllText(Path.Combine(MigrationsDirectory(), BaseSchemaFileName));

    /// <summary>Bütün miqrasiyaların mətni — bir cədvəl hansı faylda yaranırsa fərq etmir.</summary>
    private static string AllMigrationsSql() =>
        string.Join("\n", Directory.GetFiles(MigrationsDirectory(), "*.sql")
                                   .OrderBy(f => f, StringComparer.Ordinal)
                                   .Select(File.ReadAllText));

    // ─────────────── sıra ───────────────

    /// <summary>
    /// Baza sxemi HƏR ŞEYDƏN ƏVVƏL tətbiq olunmalıdır: <c>000-rls-helpers.sql</c> və sonrakılar
    /// mövcud cədvəllərə ALTER/policy yazır.
    ///
    /// <para>
    /// Ad qəsdən <c>00-</c> ilə başlayır (<c>000-</c> DEYİL): <see cref="StringComparer.Ordinal"/>
    /// sıralamasında <c>'-'</c> (45) &lt; <c>'0'</c> (48), yəni <c>00-</c> faylı <c>000-</c>-dan
    /// əvvəl gəlir. Bu, sürüşkən detaldır — testsiz növbəti fayl adı sıranı sükutla pozar.
    /// </para>
    /// </summary>
    [Fact]
    public void The_base_schema_is_applied_before_every_other_migration()
    {
        var order = SqlMigrationRunner.DiscoverFiles(MigrationsDirectory())
                                      .Select(Path.GetFileName)
                                      .ToList();

        Assert.NotEmpty(order);
        Assert.Equal(BaseSchemaFileName, order[0]);
    }

    // ─────────────── əhatə ───────────────

    /// <summary>
    /// Kodun müraciət etdiyi hər cədvəl/görünüş miqrasiyalarla YARADILMALIDIR.
    ///
    /// <para>
    /// Mənbə <c>live-schema-tables.txt</c>-dir — <see cref="LiveSchemaTableContractTests"/> onu
    /// «kod bu adları işlədə bilər» siyahısı kimi işlədir. Həmin test adın CANLI bazada
    /// olduğunu yoxlayır; bu test isə adın QURAŞDIRICI ilə gəldiyini yoxlayır. İkisi birlikdə
    /// zənciri bağlayır: kod → canlı baza → yeni müştəri bazası.
    /// </para>
    /// </summary>
    [Fact]
    public void Every_table_the_code_depends_on_is_created_by_a_migration()
    {
        var sql = AllMigrationsSql();

        var missing = LoadContractTables()
            .Where(name => !sql.Contains($"CREATE TABLE IF NOT EXISTS {name}", StringComparison.Ordinal)
                        && !sql.Contains($"CREATE OR REPLACE VIEW {name}", StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0,
            "Bu adlar kod müqaviləsindədir, lakin HEÇ BİR miqrasiya onları yaratmır — yeni "
            + "müştəridə runtime 42P01 deməkdir:\n  " + string.Join("\n  ", missing)
            + "\n\nDüzəliş: `installer/migrations/tools/` generatorlarını yenidən qaçırıb "
            + "`00-base-schema.sql`-i yenilə.");
    }

    /// <summary>
    /// Sistem rolları seed-də OLMALIDIR: quraşdırma yolu (<c>TenantProvisioningSql</c> və
    /// <c>SupabaseFirstRunSetupStores</c>) vəzifəni <c>positions.code</c> ilə axtarır və
    /// tapmasa fail-closed dayanır — proqram açılır, amma heç kim yaradıla bilmir.
    /// </summary>
    [Fact]
    public void The_seed_creates_every_system_role_the_provisioning_path_looks_up()
    {
        var sql = BaseSchemaSql();

        var missing = Enum.GetValues<SystemRole>()
            .Select(RoleCodeParser.ToDbCode)
            .Where(code => !sql.Contains($"INSERT INTO kompasos.positions", StringComparison.Ordinal)
                        || !Regex.IsMatch(sql, $@"VALUES \(NULL, '{Regex.Escape(code)}',"))
            .ToList();

        Assert.True(missing.Count == 0,
            "Bu sistem rolları seed-də yoxdur — `--provision-tenant` onları tapmayıb dayanacaq:\n  "
            + string.Join("\n  ", missing));
    }

    /// <summary>
    /// Hər icazə flag-i həm kodda (<see cref="PermissionCatalog"/>), həm də DB seed-ində olmalıdır.
    ///
    /// <para>
    /// <b>Niyə iki yerdə:</b> CLAUDE.md §5 — hər qayda həm kodda, həm DB-də. Flag DB-də yoxdursa
    /// <c>position_permissions</c>-a FK yazıla bilmir və rol defoltları sükutla boş qalır.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə BÜTÜN miqrasiyalar, təkcə baza sxemi DEYİL:</b> quraşdırma müqaviləsi «baza
    /// sxemi + bütün miqrasiyalar SIRA İLƏ»dir — operator ikisini ayrı-ayrı tətbiq etmir.
    /// Yalnız <c>00-base-schema.sql</c>-ə baxsaydıq, sonrakı miqrasiya ilə gələn hər yeni flag
    /// «seed olunmayıb» kimi görünərdi, halbuki təmiz quraşdırmada o, mövcuddur. Üstəlik baza
    /// faylı ƏL İLƏ redaktə edilmir (generatorla qurulur), yəni testi razı salmağın yeganə
    /// yolu qaydanı pozmaq olardı.
    /// </para>
    /// </summary>
    [Fact]
    public void Every_permission_flag_in_the_catalog_is_seeded_into_the_database()
    {
        var sql = AllMigrationsSql();

        var missing = PermissionCatalog.All
            .Select(d => d.DbKey)
            .Where(key => !sql.Contains($"INSERT INTO kompasos.permission_flags", StringComparison.Ordinal)
                       || !sql.Contains($"VALUES ('{key}',", StringComparison.Ordinal))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0,
            "Kataloqdakı bu flag-lər DB seed-ində yoxdur:\n  " + string.Join("\n  ", missing));
    }

    // ─────────────── təkrar icra ───────────────

    /// <summary>
    /// Hər <c>CREATE TABLE</c> idempotent olmalıdır. Fayl mövcud bazada da icra olunur
    /// (operator «hər şey yerindədirmi» deyə təkrar qaçıra bilər) — bir dənə mühafizəsiz
    /// <c>CREATE TABLE</c> bütün icranı geri qaytarardı.
    /// </summary>
    [Fact]
    public void Every_create_table_in_the_migrations_is_guarded_by_if_not_exists()
    {
        var offenders = new List<string>();

        foreach (var file in Directory.GetFiles(MigrationsDirectory(), "*.sql"))
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(file),
                         @"CREATE\s+TABLE\s+(?!IF\s+NOT\s+EXISTS)(\S+)", RegexOptions.IgnoreCase))
            {
                offenders.Add($"{Path.GetFileName(file)}: {m.Value.Trim()}");
            }
        }

        Assert.True(offenders.Count == 0,
            "Mühafizəsiz `CREATE TABLE` tapıldı (təkrar icra sınacaq):\n  "
            + string.Join("\n  ", offenders));
    }

    /// <summary>
    /// Hər miqrasiya faylı ilk əməliyyat kimi <c>client_encoding</c>-i UTF-8-ə qurmalıdır.
    ///
    /// <para>
    /// <b>Niyə:</b> Windows-da <c>psql</c> client_encoding-i konsol kod səhifəsindən (WIN1252)
    /// götürür və faylın ORTASINDA, ilk çevrilə bilməyən baytda düşür — sətir nömrəsi göstərilən
    /// yerdə isə tamamilə düzgün SQL olur. Operator üçün bu, tapılması ən çətin xətalardandır.
    /// Sətir ASCII-dir və qeyri-ASCII şərh mətnindən ƏVVƏL gəlməlidir, əks halda qoruyucunun
    /// özü serverə çatmır.
    /// </para>
    /// </summary>
    [Fact]
    public void Every_migration_pins_utf8_client_encoding_before_any_non_ascii_text()
    {
        var offenders = new List<string>();

        foreach (var file in Directory.GetFiles(MigrationsDirectory(), "*.sql"))
        {
            var text = File.ReadAllText(file);
            var guard = text.IndexOf("SET client_encoding = 'UTF8';", StringComparison.Ordinal);
            if (guard < 0) { offenders.Add($"{Path.GetFileName(file)}: qoruyucu yoxdur"); continue; }

            var firstNonAscii = text.Take(guard).Select((c, i) => (c, i)).FirstOrDefault(t => t.c > 127);
            if (firstNonAscii.c > 127)
                offenders.Add($"{Path.GetFileName(file)}: qeyri-ASCII simvol qoruyucudan ƏVVƏL "
                              + $"(mövqe {firstNonAscii.i})");
        }

        Assert.True(offenders.Count == 0, string.Join("\n  ", offenders));
    }

    /// <summary>
    /// Baza sxemindəki hər funksiya öz <c>search_path</c>-ını TƏSBİT ETMƏLİDİR.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> canlı bazadan generasiya olunan 86 funksiyanın heç birində bu bənd
    /// yox idi, gövdələr isə cədvəllərə prefikssiz müraciət edirdi (məs.
    /// <c>enforce_anti_fraud_segregation</c> → <c>FROM permission_flags</c>). Tətbiq rolunun
    /// search_path-ı isə <c>"$user", public</c> — orada <c>kompasos</c> YOXDUR, yəni həmin
    /// triggerlər «relation does not exist» ilə düşürdü. Boş bazada seed addımı məhz bunu
    /// üzə çıxardı.
    /// </para>
    /// </summary>
    [Fact]
    public void Every_function_in_the_base_schema_pins_its_own_search_path()
    {
        var sql = BaseSchemaSql();

        var offenders = Regex.Matches(sql, @"^CREATE OR REPLACE FUNCTION ([^\(]+)\((.*?)^AS \$",
                                      RegexOptions.Multiline | RegexOptions.Singleline)
            .Where(m => !m.Groups[2].Value.Contains("SET search_path", StringComparison.Ordinal))
            .Select(m => m.Groups[1].Value.Trim())
            .ToList();

        Assert.True(offenders.Count == 0,
            "Bu funksiyalar search_path-ı təsbit etmir — tətbiq rolunda «relation does not "
            + "exist» riski:\n  " + string.Join("\n  ", offenders));
    }

    // ─────────────── köməkçi ───────────────

    private static IReadOnlyList<string> LoadContractTables()
    {
        var path = Path.Combine(TestPaths.RepoRoot, "tests", "KompasOS.Infrastructure.Tests",
                                LiveTablesFileName);
        Assert.True(File.Exists(path), $"Müqavilə siyahısı tapılmadı: {path}");

        return File.ReadAllLines(path)
                   .Select(l => l.Trim())
                   .Where(l => l.Length > 0 && !l.StartsWith('#'))
                   .ToList();
    }
}
