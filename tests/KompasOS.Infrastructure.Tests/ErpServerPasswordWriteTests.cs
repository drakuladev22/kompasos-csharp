using System;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / Y-45 — 1C server parolunun ŞİFRƏLİ yazılması.
///
/// <para>
/// <b>Nə sınmışdı:</b> sxem uyğunsuzluğu (C-08) düzəldiləndən sonra «Admin serveri yadda
/// saxlaya bilmir» hissəsi həll olundu, LAKİN <c>password_encrypted</c>-ə REAL dəyər yazan
/// yol yox idi: sütun yeni sətirdə boş sətirlə doldurulurdu və <c>DO UPDATE</c> siyahısına
/// heç vaxt düşmürdü. Nəticədə konnektor 1C-yə PAROLSUZ qoşulmağa çalışırdı — yəni ERP
/// inteqrasiyası prinsipcə işləyə bilməzdi.
/// </para>
///
/// <para>
/// <b>Niyə İKİ ayrı SQL:</b> parolsuz yol (adı dəyiş, port dəyiş) mövcud şifrəli dəyərə
/// TOXUNMAMALIDIR; parollu yol isə onu YAZMALIDIR. Şərti bir SQL qurmaq mətnin plan
/// keşini pozar və testlə kilidlənməsini çətinləşdirərdi.
/// </para>
/// </summary>
public class ErpServerPasswordWriteTests
{
    /// <summary>
    /// ƏSAS REGRESSİYA: parolsuz upsert `DO UPDATE` siyahısında `password_encrypted`
    /// SAXLAMAMALIDIR — əks halda «adı dəyiş» əməliyyatı serverin parolunu SİLƏRDİ.
    /// </summary>
    [Fact]
    public void Password_less_upsert_never_overwrites_the_stored_password()
    {
        var sql = SupabaseErpServerRepository.UpsertSql;
        var doUpdate = sql[sql.IndexOf("DO UPDATE", StringComparison.Ordinal)..];

        Assert.DoesNotContain("password_encrypted", doUpdate, StringComparison.Ordinal);
    }

    /// <summary>Parollu upsert onu HƏM insert, HƏM update siyahısında yazır.</summary>
    [Fact]
    public void Password_upsert_writes_the_column_on_both_paths()
    {
        var sql = SupabaseErpServerRepository.UpsertWithPasswordSql;
        var doUpdateIndex = sql.IndexOf("DO UPDATE", StringComparison.Ordinal);

        var insertPart = sql[..doUpdateIndex];
        var updatePart = sql[doUpdateIndex..];

        Assert.Contains("password_encrypted", insertPart, StringComparison.Ordinal);
        Assert.Contains("@password", insertPart, StringComparison.Ordinal);
        Assert.Contains("password_encrypted    = EXCLUDED.password_encrypted", updatePart, StringComparison.Ordinal);
    }

    /// <summary>
    /// Hər iki variant EYNİ sütun dəstini yazır (parol istisna) — yeni sütun əlavə ediləndə
    /// birində unudulsa, bu test onu tutur.
    /// </summary>
    [Fact]
    public void Both_upserts_insert_the_same_column_set()
    {
        static string InsertColumns(string sql)
        {
            var open = sql.IndexOf('(', sql.IndexOf("erp_servers", StringComparison.Ordinal));
            var close = sql.IndexOf(')', open);
            return sql[(open + 1)..close].Replace("\r", "").Replace("\n", " ");
        }

        var plain = InsertColumns(SupabaseErpServerRepository.UpsertSql);
        var withPassword = InsertColumns(SupabaseErpServerRepository.UpsertWithPasswordSql);

        static string[] Normalize(string columns) =>
            columns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.Equal(Normalize(plain), Normalize(withPassword));
    }

    /// <summary>
    /// Parolsuz yol NOT NULL məhdudiyyətini boş sətirlə ödəyir — sətir yaradıla bilməlidir,
    /// hətta parol hələ təyin edilməmiş olsa da (server əvvəlcə yaradılır, sonra sınanır).
    /// </summary>
    [Fact]
    public void Password_less_insert_satisfies_the_not_null_constraint()
    {
        Assert.Contains("'', @interval", SupabaseErpServerRepository.UpsertSql, StringComparison.Ordinal);
    }

    /// <summary>Açıq parol SQL mətninə interpolasiya OLUNMUR — yalnız parametrlə gedir.</summary>
    [Fact]
    public void Password_is_parameterized_never_inlined()
    {
        Assert.Contains("@password", SupabaseErpServerRepository.UpsertWithPasswordSql, StringComparison.Ordinal);
        Assert.DoesNotContain("password_encrypted = '", SupabaseErpServerRepository.UpsertWithPasswordSql, StringComparison.Ordinal);
    }
}
