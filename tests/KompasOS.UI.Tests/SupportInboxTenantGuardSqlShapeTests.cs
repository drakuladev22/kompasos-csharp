using System;
using KompasOS.UI.LocalAdapters;

namespace KompasOS.UI.Tests;

/// <summary>
/// DƏSTƏK QUTUSU — MESAJ YOLLARINDA TENANT QAPISI (cross-tenant sızma).
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>MessagesAsync</c> / <c>AppendReplyAsync</c> yalnız
/// <c>ticket_id</c> ilə işləyirdi, bilet id-si isə QLOBAL unikaldır — «hansı şirkətin
/// biletidir» sualına heç nə cavab vermirdi. RLS bunu adətən tutur, LAKİN sxem sahibi /
/// superuser DSN-i ilə (repo bunu dev və lokal quraşdırma üçün normal hal sayır) RLS
/// ÜMUMİYYƏTLƏ tətbiq olunmur. Məhz o halda başqa kirayəçinin bilet id-si verilsə, həmin
/// şirkətin bütün dəstək yazışması oxunardı — yazı yolunda isə yad biletə cavab YAZILARDI.
/// </para>
///
/// <para>
/// <b>Niyə SQL mətni yoxlanılır, canlı DB deyil:</b> qüsurun forması «predikat YOXDUR»
/// idi — onu tutmaq üçün sorğunun mətni kifayətdir və test bağlantısız CI-də də işləyir.
/// Canlı RLS davranışı ayrıca (<c>Requires=Postgres</c> traitli) testlərin işidir; bu qapı
/// isə RLS-in SÖNDÜRÜLDÜYÜ halı qoruyur, yəni RLS testi onu əvəz EDƏ BİLMƏZ.
/// </para>
///
/// <para>
/// Sabitlər <c>internal</c>-dır (<c>InternalsVisibleTo</c>) — eyni naxış:
/// <c>FineReviewHoldPortsSqlShapeTests</c>.
/// </para>
/// </summary>
public class SupportInboxTenantGuardSqlShapeTests
{
    [Fact]
    public void Mesaj_oxusu_tenant_predikati_dasiyir()
    {
        // Süzgəc `EXISTS` ilədir, `JOIN` ilə deyil: bu, proyeksiya deyil — sətir sayını
        // dəyişməməlidir.
        Assert.Contains("t.tenant_id = @tenantId", SupabaseSupportInboxSource.MessagesSql, StringComparison.Ordinal);
        Assert.Contains("EXISTS", SupabaseSupportInboxSource.MessagesSql, StringComparison.Ordinal);
    }

    [Fact]
    public void Cavab_yazisi_tenant_predikati_dasiyir()
    {
        // `VALUES` forması sətri ŞƏRTSİZ yazırdı. İndi yazı yalnız bilet cari şirkətə aid
        // olduqda baş verir.
        Assert.Contains("t.tenant_id = @tenantId", SupabaseSupportInboxSource.InsertReplySql, StringComparison.Ordinal);
        Assert.DoesNotContain("VALUES", SupabaseSupportInboxSource.InsertReplySql, StringComparison.Ordinal);
    }

    [Fact]
    public void SLA_mohuru_tenant_predikati_dasiyir()
    {
        // Oxu sızmasından FƏRQLİ olaraq bu, yad sətrin DƏYİŞDİRİLMƏSİdir.
        Assert.Contains("tenant_id = @tenantId", SupabaseSupportInboxSource.TouchFirstResponseSql, StringComparison.Ordinal);
    }

    [Fact]
    public void Siyahi_sorgusu_tenant_predikati_dasiyir()
    {
        // Bu yol əvvəldən düzgün idi — reqressiya qapısı olaraq kilidlənir.
        Assert.Contains("tenant_id = @tenantId", SupabaseSupportInboxSource.ListSqlTemplate, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(nameof(SupabaseSupportInboxSource.MessagesSql))]
    [InlineData(nameof(SupabaseSupportInboxSource.InsertReplySql))]
    [InlineData(nameof(SupabaseSupportInboxSource.TouchFirstResponseSql))]
    [InlineData(nameof(SupabaseSupportInboxSource.ListSqlTemplate))]
    public void Hec_bir_sorgu_string_interpolasiyasi_izi_dasimir(string which)
    {
        // 100% parameterized (CLAUDE.md §4). `{` işarəsi sorğu mətnində interpolasiyanın
        // (və ya `string.Format`-ın) ilk əlamətidir.
        var sql = which switch
        {
            nameof(SupabaseSupportInboxSource.MessagesSql) => SupabaseSupportInboxSource.MessagesSql,
            nameof(SupabaseSupportInboxSource.InsertReplySql) => SupabaseSupportInboxSource.InsertReplySql,
            nameof(SupabaseSupportInboxSource.TouchFirstResponseSql) => SupabaseSupportInboxSource.TouchFirstResponseSql,
            _ => SupabaseSupportInboxSource.ListSqlTemplate,
        };

        Assert.DoesNotContain('{', sql);
    }
}
