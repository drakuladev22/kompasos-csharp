using System;
using System.Linq;
using KompasOS.UI.LocalAdapters;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// REQRESSİYA QAPISI — dəstək qutusu 009 miqrasiyası TƏTBİQ OLUNMADAN da işləməlidir.
///
/// <para>
/// <b>Nə sınmışdı:</b> filial süzgəci əlavə edilərkən sorğuya birbaşa
/// <c>t.from_store_id</c> yazılmışdı. Həmin sütun yalnız <c>009-support-branch-channel.sql</c>
/// ilə gəlir, operator isə miqrasiyaları öz vaxtında tətbiq edir. Nəticədə ƏVVƏLDƏN İŞLƏYƏN
/// Dəstək Qutusu ekranı yeni funksiya ucbatından tamamilə <c>42703</c> ilə dayanırdı —
/// ekranda «Əməliyyat tamamlanmadı» yazırdı və heç bir müraciət görünmürdü.
/// </para>
///
/// <para>
/// <b>Niyə mətn testi:</b> hər iki formanı canlı bazada yoxlamaq üçün biri 009-lu, digəri
/// 009-suz iki Postgres nüsxəsi lazımdır. Sorğunun FORMASI isə bağlantısız yoxlanıla bilir
/// və qüsurun kökü məhz forma idi.
/// </para>
/// </summary>
public class SupportInboxSchemaAdaptiveTests
{
    /// <summary>
    /// <c>--</c> şərhlərini atır. Sual «icra olunan SQL bu sütuna müraciət edirmi»dir;
    /// şərhdə adın çəkilməsi Postgres üçün heç nə demir və qapını yalançı şəkildə sındırardı.
    /// </summary>
    private static string WithoutComments(string sql) =>
        string.Join('\n', sql.Split('\n')
            .Select(line =>
            {
                var i = line.IndexOf("--", StringComparison.Ordinal);
                return i >= 0 ? line[..i] : line;
            }));

    [Fact]
    public void Miqrasiyasiz_formada_yeni_sutunlar_ISTIFADE_OLUNMUR()
    {
        var sql = WithoutComments(SupabaseSupportInboxSource.BuildListSql(hasBranchColumns: false));

        Assert.DoesNotContain("from_store_id", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("to_store_id", sql, StringComparison.Ordinal);

        // Süzgəc YENƏ işləyir — sadəcə işçinin öz filialına görə.
        Assert.Contains("e.store_id", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Miqrasiyali_formada_danisigi_baslatan_filial_ustundur()
    {
        var sql = SupabaseSupportInboxSource.BuildListSql(hasBranchColumns: true);

        // Filial danışığında `from_store_id` işçinin öz filialından daha dəqiqdir:
        // mərkəzdən yazan CEO konkret filialın adından danışa bilir.
        Assert.Contains("COALESCE(t.from_store_id, e.store_id)", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Hec_bir_formada_marker_qalmir()
    {
        // Marker sızsaydı Postgres onu sütun adı sanıb 42601 ilə dayanardı.
        Assert.DoesNotContain("@@STORE@@", SupabaseSupportInboxSource.BuildListSql(true), StringComparison.Ordinal);
        Assert.DoesNotContain("@@STORE@@", SupabaseSupportInboxSource.BuildListSql(false), StringComparison.Ordinal);
    }

    [Fact]
    public void Hec_bir_formada_tenant_suzgeci_itmir()
    {
        // Tenant təcridi süzgəc formasından ASILI OLMAMALIDIR.
        foreach (var sql in new[]
                 {
                     SupabaseSupportInboxSource.BuildListSql(true),
                     SupabaseSupportInboxSource.BuildListSql(false),
                 })
        {
            Assert.Contains("t.tenant_id = @tenantId", sql, StringComparison.Ordinal);
        }
    }
}
