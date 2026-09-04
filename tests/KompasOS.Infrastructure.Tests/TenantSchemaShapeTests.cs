using System;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Tenant sxeminin FORMASINI kilidləyir. Bu testlər canlı bazada baş verən konkret
/// nasazlıqdan doğub:
/// <c>PostgresException 42P01: relation "kompasos.tenants" does not exist</c> —
/// cədvəl <c>vendor</c> sxemindədir. Nəticədə Root Control-un şirkət seçicisi həmişə boş
/// qalırdı (heç bir Root parametri saxlanıla bilmirdi), <c>--provision-tenant</c> isə
/// tamamilə dayanırdı.
/// <para>
/// Provisioning PRODUKSIYA bazasına yazdığı üçün testdə İCRA EDİLMİR — icra oluna bilən
/// hissə (SQL mətni + validasiya) <see cref="TenantProvisioningSql"/>-ə saf funksiya kimi
/// ayrılıb və burada yoxlanılır. Qalan hissə (tranzaksiya sırası, parametr bağlama)
/// yalnız canlı bazada yoxlana bilər.
/// </para>
/// </summary>
public class TenantSchemaShapeTests
{
    // ─────────────── Root Control şirkət seçicisi ─────────────── //

    [Fact]
    public void Tenant_Siyahisi_vendor_tenants_Sxemine_Gedir()
    {
        var sql = SupabaseRootControlTenantDirectory.ListSql;

        Assert.Contains("vendor.tenants", sql, StringComparison.Ordinal);
        // Regressiya: `kompasos.tenants` mövcud deyil — bir daha ora qayıtmasın.
        Assert.DoesNotContain("kompasos.tenants", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Tenant_Siyahisi_tenant_id_Oxuyur_id_Sutununu_YOX()
    {
        var sql = SupabaseRootControlTenantDirectory.ListSql;

        Assert.Contains("tenant_id", sql, StringComparison.Ordinal);
        Assert.Contains("company_name", sql, StringComparison.Ordinal);
        Assert.Contains("status", sql, StringComparison.Ordinal);

        // `id` və `tenant_id` AYRI sütunlardır; scope dəyəri `tenant_id`-dir. `id` seçilsəydi
        // Root parametrləri mövcud olmayan tenant-ə yazılardı və istifadəçi «saxlanıldı»
        // görüb dəyişikliyin tətbiq olunmadığını sonra kəşf edərdi.
        // SELECT siyahısında müstəqil `id` sütunu OLMAMALIDIR.
        var select = sql[..sql.IndexOf(" FROM ", StringComparison.Ordinal)];
        foreach (var col in select["SELECT ".Length..].Split(','))
            Assert.NotEqual("id", col.Trim());
    }

    // ─────────────── Provisioning INSERT-ləri ─────────────── //

    [Fact]
    public void Vendor_Tenant_Insert_Her_Iki_Acari_Ve_license_key_Yazir()
    {
        var sql = TenantProvisioningSql.InsertVendorTenantSql;

        Assert.Contains("INSERT INTO vendor.tenants", sql, StringComparison.Ordinal);
        Assert.Contains("id", sql, StringComparison.Ordinal);
        Assert.Contains("tenant_id", sql, StringComparison.Ordinal);
        // Sütun adı `company_name`-dir — `name`/`display_name` DEYİL (köhnə kod onları axtarırdı).
        Assert.Contains("company_name", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("display_name", sql, StringComparison.Ordinal);
        // `license_key` NOT NULL və DEFOLTSUZDUR — göndərilməsə `23502`.
        Assert.Contains("license_key", sql, StringComparison.Ordinal);
        // `status` bilərəkdən verilmir → DB defoltu 'ODENIS_GOZLENILIR'.
        Assert.DoesNotContain("status", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Employee_Insert_Sxemde_MOVCUD_OLMAYAN_Sutunlara_Istinad_Etmir()
    {
        var sql = TenantProvisioningSql.InsertEmployeeSql;

        // Bu dördü snapshot-da YOXDUR — köhnə adaptiv kod məhz onları axtarırdı və
        // tapmayanda sükutla atlayırdı.
        Assert.DoesNotContain("full_name", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("display_name", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("role", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("failed_pin_attempts", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Employee_Insert_Butun_NOT_NULL_Sutunlari_Doldurur()
    {
        var sql = TenantProvisioningSql.InsertEmployeeSql;

        // NOT NULL + defoltsuz: tenant_id, position_id, first_name, last_name.
        foreach (var col in new[] { "tenant_id", "position_id", "first_name", "last_name" })
            Assert.Contains(col, sql, StringComparison.Ordinal);
        // E-poçt sütununun adı `notification_email`-dir, `email` deyil.
        Assert.Contains("notification_email", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Rol_position_code_Uzerinden_Tapilir_role_code_Sutunu_Yoxdur()
    {
        var sql = TenantProvisioningSql.SelectPositionIdByCodeSql;

        Assert.Contains("kompasos.positions", sql, StringComparison.Ordinal);
        Assert.Contains("code = @code", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("role_code", sql, StringComparison.Ordinal);
        // Yeni tenant-in öz rol sətri hələ yoxdursa qlobal (tenant_id IS NULL) sətir götürülür.
        Assert.Contains("tenant_id IS NULL", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Lovber_Sutunlari_license_tenants_Sxemine_Uygundur()
    {
        var sql = TenantProvisioningSql.InsertLicenseTenantSql;

        Assert.Contains("kompasos.license_tenants", sql, StringComparison.Ordinal);
        // Ad sütunu `tenant_name`-dir (`name` DEYİL), e-poçt `company_contact_email`
        // (`contact_email` DEYİL) — köhnə `SupabaseTenantProvisioning` səhv adları işlədir.
        Assert.Contains("tenant_name", sql, StringComparison.Ordinal);
        Assert.Contains("company_contact_email", sql, StringComparison.Ordinal);
        Assert.Contains("license_key_hash", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void FK_Hedefi_Sxem_Ile_Birlikde_Oxunur_regclass_Ile_YOX()
    {
        // `search_path` `kompasos`-u ehtiva etmir/edə bilər — `regclass::text` prefiksi
        // atsa müqayisə səssizcə uğursuz olar və lövbər sətri yazılmazdı.
        var sql = TenantProvisioningSql.SelectTenantFkTargetSql;

        Assert.Contains("nspname", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("confrelid::regclass::text", sql, StringComparison.Ordinal);
    }

    // ─────────────── Validasiya DB CHECK-lərinin güzgüsüdür ─────────────── //

    [Theory]
    [InlineData("ceo", true)]
    [InlineData("m.bayramov", true)]
    [InlineData("root", true)]
    [InlineData("ab", false)]        // 3 simvoldan qısa
    [InlineData(".ceo", false)]      // hərf/rəqəmlə başlamır
    [InlineData("ce o", false)]      // boşluq
    [InlineData("ceo@acme", false)]  // icazəsiz simvol
    [InlineData("", false)]
    public void Username_DB_CHECK_i_Ile_Eyni_Qaydani_Tetbiq_Edir(string username, bool valid) =>
        Assert.Equal(valid, TenantProvisioningSql.IsValidUsername(username));

    [Theory]
    [InlineData("info@acme.az", true)]
    [InlineData("a@b.c", true)]
    [InlineData("info@acme", false)]   // nöqtəli domen yoxdur
    [InlineData("acme.az", false)]
    [InlineData("", false)]
    public void Email_DB_CHECK_i_Ile_Eyni_Qaydani_Tetbiq_Edir(string email, bool valid) =>
        Assert.Equal(valid, TenantProvisioningSql.IsValidEmail(email));

    [Theory]
    [InlineData("Məmməd Bayramov", "Məmməd", "Bayramov")]
    [InlineData("  Rəşad   Abılov  ", "Rəşad", "Abılov")]
    [InlineData("Əli Vəliyev Həsənov", "Əli", "Vəliyev Həsənov")]
    [InlineData("Cher", "Cher", "")]   // soyad NOT NULL-dur → boş sətir, null yox
    public void Tam_Ad_Ilk_Bosluqdan_Bolunur(string full, string first, string last)
    {
        var (f, l) = TenantProvisioningSql.SplitFullName(full);
        Assert.Equal(first, f);
        Assert.Equal(last, l);
    }

    // ─────────────── Lisenziya açarı ─────────────── //

    [Fact]
    public void Lisenziya_Acari_Formatlidir_Ve_Tekrarlanmir()
    {
        var a = TenantProvisioningSql.GenerateLicenseKey();
        var b = TenantProvisioningSql.GenerateLicenseKey();

        Assert.Matches("^KOM(-[A-Z2-9]{4}){4}$", a);
        Assert.NotEqual(a, b);
        // Səhv oxunan simvollar TƏSADÜFİ hissədə olmamalıdır (açar əl ilə köçürülür).
        // «KOM» sabit prefiksdir, ona görə ondan sonrası yoxlanılır.
        var body = a["KOM".Length..];
        foreach (var ch in new[] { 'O', 'I', 'L', '0', '1' })
            Assert.DoesNotContain(ch.ToString(), body, StringComparison.Ordinal);
    }

    [Fact]
    public void Lisenziya_Hashi_SHA256_Hex_dir_Ve_Determinstdir()
    {
        var h = TenantProvisioningSql.HashLicenseKey("KOM-ABCD-EFGH-JKMN-PQRS");

        Assert.Equal(64, h.Length);
        Assert.Matches("^[0-9a-f]{64}$", h);
        Assert.Equal(h, TenantProvisioningSql.HashLicenseKey("KOM-ABCD-EFGH-JKMN-PQRS"));
        Assert.NotEqual(h, TenantProvisioningSql.HashLicenseKey("KOM-ABCD-EFGH-JKMN-PQRT"));
    }
}
