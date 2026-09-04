using System;
using System.Collections.Generic;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <see cref="SupabaseBirthdayDirectory"/> sorğusunun forması.
///
/// <para>
/// <b>Niyə sətir testi:</b> bu sorğunun üç şərti təhlükəsizlik qərarıdır (tenant izolyasiyası,
/// deaktiv işçi, anonimləşdirilmiş işçi) və biri sükutla silinsə heç bir ekran xəta verməz —
/// sadəcə görünməməli ad görünərdi.
/// </para>
/// </summary>
public class BirthdayDirectorySqlShapeTests
{
    private static string Sql() =>
        SupabaseBirthdayDirectory.SqlTemplate.Replace(
            "{0}",
            SupabaseBirthdayDirectory.NameExpressionFor(
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "full_name" }),
            StringComparison.Ordinal);

    [Fact]
    public void Tenant_Suzgeci_Mecburidir()
    {
        // `@t::uuid IS NULL OR ...` naxışı BURADA İSTİFADƏ OLUNMUR: ad günü Root scope-da
        // oxunmur (use case fail-closed), ona görə süzgəc şərtsiz bərabərlikdir.
        Assert.Contains("e.tenant_id = @t", Sql(), StringComparison.Ordinal);
    }

    [Fact]
    public void Deaktiv_Ve_Anonimlesdirilmis_Isci_Suzulur()
    {
        var sql = Sql();
        Assert.Contains("e.is_active", sql, StringComparison.Ordinal);
        // GDPR-tipli silinmə: anonimləşdirilmiş işçinin adı GÖSTƏRİLMİR.
        Assert.Contains("e.data_anonymized_at IS NULL", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Sorgu_ILI_Nezere_Almir_Yalniz_Ay_Gun()
    {
        var sql = Sql();

        Assert.Contains("EXTRACT(MONTH FROM e.date_of_birth)", sql, StringComparison.Ordinal);
        Assert.Contains("EXTRACT(DAY   FROM e.date_of_birth)", sql, StringComparison.Ordinal);
        // Doğum İLİ nə seçilir, nə də süzgəcə girir — yaş həssas sahədir.
        Assert.DoesNotContain("EXTRACT(YEAR", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Il_Serhedi_Ucun_OR_Qolu_Var()
    {
        var sql = Sql();

        // Dolanan pəncərə (28 dekabr → 3 yanvar) yalnız `BETWEEN` ilə İŞLƏMƏZ.
        Assert.Contains("@wrap AND", sql, StringComparison.Ordinal);
        Assert.Contains(">= @from OR", sql, StringComparison.Ordinal);
        Assert.Contains("NOT @wrap AND", sql, StringComparison.Ordinal);
        Assert.Contains("BETWEEN @from AND @to", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Ay_Gun_Acari_BirthdayCalendar_Ile_Eyni_Dusturdur()
    {
        // C# tərəfdə `ay * 100 + gün`; SQL-də eyni ifadə olmalıdır, əks halda süzgəc və
        // gün-fərqi hesablaması bir-birindən sürüşərdi.
        Assert.Contains("b.bmonth * 100 + b.bday", Sql(), StringComparison.Ordinal);
    }

    [Fact]
    public void Sorgu_Tam_Parametrlesdirilib()
    {
        var sql = Sql();

        // Ad ifadəsi sxemadan gələn SABİT ad siyahısındandır; başqa heç bir dəyər
        // sətirə birləşdirilmir.
        Assert.DoesNotContain("{0}", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("'||", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("full_name", "e.full_name")]
    [InlineData("display_name", "e.display_name")]
    [InlineData("name", "e.name")]
    [InlineData("username", "e.username")]
    public void Ad_Sutunu_Sxemaya_Uygunlasir(string column, string expected)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { column };
        Assert.Equal(expected, SupabaseBirthdayDirectory.NameExpressionFor(columns));
    }

    [Fact]
    public void Ad_Soyad_Ayri_Sutunlardadirsa_NULL_Tehlukesiz_Birlesdirilir()
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "first_name", "last_name" };
        var expr = SupabaseBirthdayDirectory.NameExpressionFor(columns);

        // `||` ilə birləşdirmə soyad NULL olanda BÜTÜN adı NULL edərdi.
        Assert.Contains("concat_ws", expr, StringComparison.Ordinal);
        Assert.DoesNotContain("||", expr, StringComparison.Ordinal);
    }

    [Fact]
    public void Ad_Sutunu_Tapilmasa_Id_Fallback_Olur()
    {
        var expr = SupabaseBirthdayDirectory.NameExpressionFor(
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "id" });

        // Boş ad UYDURULMUR — heç olmasa identifikator göstərilir.
        Assert.Equal("e.id::text", expr);
    }
}
