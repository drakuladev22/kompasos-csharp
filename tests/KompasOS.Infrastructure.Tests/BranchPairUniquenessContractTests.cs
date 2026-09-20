using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// STRUKTUR QAPISI — filial danışığının yarış müdafiəsi HƏR İKİ qatda mövcuddur.
///
/// <para>
/// CLAUDE.md §5: «Hər qayda İKİ yerdədir — kodda və DB-də. Birini dəyişəndə DİGƏRİ də
/// dəyişməlidir.» Eyni mağaza cütlüyü üçün BİR açıq bilet qaydası da belədir:
/// </para>
/// <list type="number">
///   <item><b>DB qatı:</b> <c>010-support-branch-pair-uniqueness.sql</c>
///         <c>uq_support_branch_open_pair</c> qismən unikal indeksini yaradır;</item>
///   <item><b>Kod qatı:</b> <c>SupabaseSupportTicketRepository</c> həmin indeksin
///         <c>23505</c> pozuntusunu <c>DuplicateBranchConversationException</c>-a çevirir,
///         use-case isə mövcud biletə qoşulur.</item>
/// </list>
///
/// <para>
/// <b>Niyə bu test olmasa uyğunsuzluq SÜKUTLA keçir:</b> tərcümə indeksin ADINA görə
/// seçilir (<c>ex.ConstraintName == BranchPairUniqueIndexName</c>). Ad bir qatda dəyişsə,
/// pozuntu artıq tanınmaz və XAM <c>PostgresException</c> yuxarı sızardı: istifadəçi mesaj
/// göndərəndə izahsız xəta görər, «oxu-yenidən» naxışı isə heç vaxt işə düşməzdi. Heç bir
/// unit test bunu tutmazdı, çünki hər iki qat AYRILIQDA düzgün qalır.
/// </para>
///
/// <para>
/// <b>Niyə mətn skanı kifayətdir:</b> hər iki qat repodadır, ona görə uyğunsuzluğu tapmaq
/// üçün DB bağlantısı lazım deyil — test bağlantısız CI-də də işləyir (eyni naxış:
/// <c>MasterChannelExistsInBothLayersTests</c>).
/// </para>
/// </summary>
public sealed class BranchPairUniquenessContractTests
{
    private const string MigrationFile = "010-support-branch-pair-uniqueness.sql";

    [Fact]
    public void Kod_qatinin_indeks_adi_miqrasiyadaki_ADLA_eynidir()
    {
        var sql = ReadMigration();

        Assert.Contains(
            $"CREATE UNIQUE INDEX {SupabaseSupportTicketRepository.BranchPairUniqueIndexName}",
            sql,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Indeks_QISMEN_dir_ve_kodun_ACIQ_terifi_ile_uygundur()
    {
        // Predikat kodun «açıq» tərifi ilə HƏRFƏN eyni olmalıdır
        // (`FindOpenBranchTicketAsync`: `status <> 'CLOSED'`). Fərqli olsaydılar, indeks
        // kodun tapa bilmədiyi bir sətri qoruyar və istifadəçi «danışıq var, amma
        // görünmür» vəziyyətinə düşərdi.
        var sql = ReadMigration();

        Assert.Contains("WHERE channel = 'BRANCH'::kompasos.support_channel", sql, StringComparison.Ordinal);
        Assert.Contains("status <> 'CLOSED'::kompasos.ticket_status", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Indeks_aciri_SIMMETRIKDIR()
    {
        // (A→B) və (B→A) EYNİ danışıqdır. Açar `(from_store_id, to_store_id)` olsaydı,
        // iki FƏRQLİ açar verər və indeks tam bu ssenarini — yəni düzəltmək istədiyimiz
        // yeganə ssenarini — buraxardı.
        var sql = ReadMigration();

        // Sıralanmış cütlük: kiçik uuid birinci, böyük uuid ikinci.
        Assert.Contains(
            "CASE WHEN from_store_id < to_store_id THEN from_store_id ELSE to_store_id END",
            sql, StringComparison.Ordinal);
        Assert.Contains(
            "CASE WHEN from_store_id < to_store_id THEN to_store_id   ELSE from_store_id END",
            sql, StringComparison.Ordinal);

        // `LEAST`/`GREATEST` İŞLƏDİLMİR — volatillik təsnifatı Postgres versiyaları
        // arasında mübahisəlidir və indeks ifadəsi IMMUTABLE olmalıdır.
        Assert.DoesNotContain("LEAST(", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Tenant_aciri_indeksin_BIRINCI_sutunudur()
    {
        // Tenant olmadan iki AYRI şirkətin eyni adlı filial cütlüyü bir-birini bloklayardı.
        var sql = ReadMigration();
        var create = Regex.Match(sql, @"CREATE UNIQUE INDEX\s+\w+\s+ON\s+[\w\.]+\s+USING btree \((.*?)\)\s*WHERE",
            RegexOptions.Singleline);

        Assert.True(create.Success, "CREATE UNIQUE INDEX ifadəsi tapılmadı — miqrasiyanın forması dəyişib.");
        Assert.StartsWith("tenant_id", create.Groups[1].Value.Trim(), StringComparison.Ordinal);
    }

    [Fact]
    public void Miqrasiya_movcud_dublikatlarda_SINMIR()
    {
        // Fail-open, lakin SÜKUTSUZ: bazada artıq dublikat varsa indeks atılır və operator
        // WARNING alır. Düz `CREATE UNIQUE INDEX` yazsaydıq, bütün fayl `23505` ilə dayanar
        // və runner SONRAKI miqrasiyaları da buraxmazdı — bir tarixi qüsura görə
        // quraşdırmanın qalan hissəsi girov qalardı.
        var sql = ReadMigration();

        Assert.Contains("RAISE WARNING", sql, StringComparison.Ordinal);
        Assert.Contains("WHEN unique_violation THEN", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Miqrasiya_009_dan_asili_oldugunu_ACIQ_deyir()
    {
        // `from_store_id`/`to_store_id` sütunlarını 009 əlavə edir. Fayl psql-ə əl ilə
        // verilsə, asılılıq qapısı olmadan xəta `42703 column does not exist` kimi
        // görünərdi — səbəbi gizlədən forma.
        var sql = ReadMigration();

        Assert.Contains("RAISE EXCEPTION", sql, StringComparison.Ordinal);
        Assert.Contains("009-support-branch-channel.sql", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Fayl_UTF8_qapisi_ile_baslayir()
    {
        // psql Windows-da `client_encoding`-i konsol kod səhifəsinə (WIN1252) qoyur və ilk
        // çevrilməyən baytda fayl ORTASINDA sınır. Fayl isə Azərbaycan dilində şərhlərlə
        // doludur, yəni qapı BİRİNCİ qeyri-ASCII işarədən ƏVVƏL gəlməlidir.
        //
        // Yoxlama mövqeyə görədir, `StartsWith`-ə görə deyil: faylın başındakı izahedici
        // ASCII şərh blokunu qadağan etməyin səbəbi yoxdur, çevrilməyən BAYT isə var.
        var sql = ReadMigration();

        var guard = sql.IndexOf("SET client_encoding = 'UTF8';", StringComparison.Ordinal);
        Assert.True(guard >= 0, "client_encoding qapısı yoxdur — fayl psql-də ortadan sına bilər.");

        var firstNonAscii = sql.AsSpan().IndexOfAnyExceptInRange('\0', '\u007F');
        if (firstNonAscii >= 0)
            Assert.True(
                guard < firstNonAscii,
                $"client_encoding qapısı {guard} mövqeyindədir, ilk qeyri-ASCII işarə isə "
                + $"{firstNonAscii} — qapı GEC gəlir və psql həmin baytda sına bilər.");
    }

    // ─────────────────────────── infrastruktur ───────────────────────────

    private static string ReadMigration() =>
        File.ReadAllText(Path.Combine(RepoRoot(), "installer", "migrations", MigrationFile), Encoding.UTF8);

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
