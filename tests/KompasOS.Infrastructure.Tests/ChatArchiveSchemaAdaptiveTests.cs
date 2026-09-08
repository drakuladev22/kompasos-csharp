using System;
using System.Linq;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// REQRESSİYA QAPISI — Söhbət Arxivi 009 miqrasiyası TƏTBİQ OLUNMADAN da işləməlidir.
///
/// <para>
/// <b>Nə sınmışdı:</b> arxiv sorğusunun sütunlarının HAMISI marker arxasında adaptiv idi —
/// bir dənəsindən başqa. <c>WHERE</c> bəndindəki <c>t.to_store_id</c> xam qalmışdı və
/// miqrasiya tətbiq olunmamış bazada bütün arxiv <c>42703</c> ilə dayanırdı. Ekranda
/// «Siyahı yüklənmədi» görünürdü.
/// </para>
///
/// <para>
/// <b>Dərs:</b> «əksəriyyəti adaptiv etmək» heç nə demir — bir xam istinad kifayətdir.
/// Ona görə bu test sütun adlarını AXTARIR, əvəzləmələri saymır.
/// </para>
/// </summary>
public class ChatArchiveSchemaAdaptiveTests
{
    /// <summary>YALNIZ 009 ilə gələn sütunlar.</summary>
    private static readonly string[] PostMigrationColumns =
    {
        "from_store_id", "to_store_id", "is_deleted", "sender_store_id",
    };

    /// <summary>
    /// <c>--</c> şərhlərini atır: sual «icra olunan SQL bu sütuna müraciət edirmi»dir,
    /// şərhdə adın çəkilməsi Postgres üçün heç nə demir.
    /// </summary>
    private static string WithoutComments(string sql) =>
        string.Join('\n', sql.Split('\n').Select(line =>
        {
            var i = line.IndexOf("--", StringComparison.Ordinal);
            return i >= 0 ? line[..i] : line;
        }));

    [Fact]
    public void Miqrasiyasiz_siyahi_sorgusu_yeni_sutunlara_TOXUNMUR()
    {
        var sql = WithoutComments(SupabaseChatArchiveSource.BuildListSql(has: false));

        foreach (var column in PostMigrationColumns)
        {
            Assert.False(sql.Contains(column, StringComparison.Ordinal),
                $"«{column}» 009-suz sorğuda qalıb — miqrasiyasız bazada 42703 verəcək.");
        }
    }

    [Fact]
    public void Miqrasiyasiz_mesaj_sorgusu_yeni_sutunlara_TOXUNMUR()
    {
        var sql = WithoutComments(SupabaseChatArchiveSource.BuildMessagesSql(has: false));

        foreach (var column in PostMigrationColumns)
        {
            Assert.False(sql.Contains(column, StringComparison.Ordinal),
                $"«{column}» 009-suz mesaj sorğusunda qalıb — miqrasiyasız bazada 42703 verəcək.");
        }
    }

    [Fact]
    public void Miqrasiyali_formada_yeni_sutunlar_ISTIFADE_OLUNUR()
    {
        // Adaptivlik «heç vaxt istifadə etmə» demək deyil — 009 tətbiq olunanda filiallar
        // arası məlumat GÖRÜNMƏLİDİR, əks halda funksiya sükutla yarımçıq qalardı.
        var list = SupabaseChatArchiveSource.BuildListSql(has: true);
        Assert.Contains("from_store_id", list, StringComparison.Ordinal);
        Assert.Contains("to_store_id", list, StringComparison.Ordinal);

        var messages = SupabaseChatArchiveSource.BuildMessagesSql(has: true);
        Assert.Contains("is_deleted", messages, StringComparison.Ordinal);
        Assert.Contains("sender_store_id", messages, StringComparison.Ordinal);
    }

    [Fact]
    public void Hec_bir_formada_marker_qalmir()
    {
        // Sızan marker Postgres üçün sintaksis xətasıdır (42601).
        foreach (var sql in new[]
                 {
                     SupabaseChatArchiveSource.BuildListSql(true),
                     SupabaseChatArchiveSource.BuildListSql(false),
                     SupabaseChatArchiveSource.BuildMessagesSql(true),
                     SupabaseChatArchiveSource.BuildMessagesSql(false),
                 })
        {
            Assert.DoesNotContain("@@", sql, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Hec_bir_formada_tenant_suzgeci_itmir()
    {
        foreach (var sql in new[]
                 {
                     SupabaseChatArchiveSource.BuildListSql(true),
                     SupabaseChatArchiveSource.BuildListSql(false),
                 })
        {
            Assert.Contains("t.tenant_id = @tenantId", sql, StringComparison.Ordinal);
        }
    }
}
