using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// `--provision-tenant` rejiminin SAF (I/O-suz) hissəsi: SQL mətnləri, sxem
/// invariantları və giriş validasiyası. Bura ayrılmasının səbəbi — provisioning
/// PRODUKSIYA bazasına yazır, ona görə testdə icra edilə bilməz; ən azı SQL-in
/// FORMASI (hansı sxem, hansı sütunlar) DB olmadan kilidlənməlidir.
///
/// <para>
/// <b>Mənbə:</b> <c>%ProgramData%\KompasOS\schema-snapshot.json</c> (canlı bazadan
/// çıxarılıb). Sütun adları TƏXMİN DEYİL — snapshot-dan götürülüb. Əvvəlki adaptiv
/// «sütun varsa əlavə et» yanaşması buradan çıxarılıb: o, sütun adı səhv olanda
/// sükutla ATLAYIRDI və NOT NULL sütunlar INSERT-dən düşüb <c>23502</c> verirdi.
/// </para>
/// </summary>
public static class TenantProvisioningSql
{
    // ─────────────── Cədvəl adları (sxem daxil) ─────────────── //

    /// <summary>Vendor reyestri. DİQQƏT: <c>kompasos</c> sxemində DEYİL — <c>vendor</c> sxemindədir.</summary>
    public const string VendorTenantsTable = "vendor.tenants";

    /// <summary>
    /// Tenant «lövbəri»: <c>kompasos.stores.tenant_id</c> və <c>kompasos.employees.tenant_id</c>
    /// FK-ları bu cədvələ baxır və (FirstRunSetupUseCase şərhinə görə) per-tenant
    /// <c>positions</c> seed-i də ona bağlıdır. Ona görə sıra: lövbər → positions oxu → stores → employees.
    /// </summary>
    public const string TenantAnchorTable = "kompasos.license_tenants";

    // ─────────────── INSERT-lər ─────────────── //

    /// <summary>
    /// <c>vendor.tenants</c> sətri. <c>id</c> (PK) və <c>tenant_id</c> (UNIQUE, scope dəyəri)
    /// AYRI sütunlardır — hər ikisi açıq verilir.
    /// <para>
    /// <c>status</c> bilərəkdən GÖNDƏRİLMİR: DB defoltu <c>'ODENIS_GOZLENILIR'</c>-dir
    /// (<c>tenants_status_check</c> yalnız AKTIV/ODENIS_GOZLENILIR/DEAKTIV qəbul edir).
    /// Yeni müştəri ödəniş gözləyən statusda başlamalıdır — vendor onu sonra AKTIV edir.
    /// </para>
    /// <para><c>license_key</c> NOT NULL və DEFOLTSUZDUR — verilməsə <c>23502</c>.</para>
    /// </summary>
    public const string InsertVendorTenantSql =
        "INSERT INTO vendor.tenants (id, tenant_id, company_name, license_key, contact_email) " +
        "VALUES (@id, @tenant_id, @company_name, @license_key, @contact_email)";

    /// <summary>
    /// <c>kompasos.license_tenants</c> lövbər sətri. <c>company_contact_email</c> NOT NULL-dur
    /// VƏ <c>chk_tenant_company_contact_email</c> ilə e-poçt formatı tələb edir.
    /// <c>status</c>, <c>grace_period_days</c>, <c>offline_grace_days</c>, <c>service_tier</c>
    /// defolta buraxılır.
    /// </summary>
    public const string InsertLicenseTenantSql =
        "INSERT INTO kompasos.license_tenants " +
        "(tenant_id, tenant_name, license_key_hash, company_contact_email) " +
        "VALUES (@tenant_id, @tenant_name, @license_key_hash, @contact_email) " +
        "ON CONFLICT (tenant_id) DO NOTHING";

    /// <summary><c>timezone</c>/<c>is_active</c>/<c>created_at</c>/<c>updated_at</c> defolta buraxılır.</summary>
    public const string InsertStoreSql =
        "INSERT INTO kompasos.stores (id, tenant_id, code, name, brand, address) " +
        "VALUES (@id, @tenant_id, @code, @name, @brand, @address)";

    /// <summary>
    /// <c>kompasos.employees</c> — sabit formalı INSERT.
    /// <para>
    /// Sxemdə <b>nə <c>full_name</c>, nə <c>role</c>, nə <c>position</c>, nə <c>email</c> var</b>:
    /// ad <c>first_name</c>+<c>last_name</c>, rol isə <c>position_id</c> → <c>kompasos.positions.code</c>
    /// üzərindən gedir, e-poçt sütunu <c>notification_email</c>-dir.
    /// </para>
    /// <para>
    /// <c>chk_employee_auth</c>: <c>pin_hash IS NOT NULL OR (username IS NOT NULL AND password_hash IS NOT NULL)</c>
    /// — CEO parolla, Root PIN-lə bu şərti ödəyir.
    /// </para>
    /// </summary>
    public const string InsertEmployeeSql =
        "INSERT INTO kompasos.employees " +
        "(id, tenant_id, position_id, store_id, first_name, last_name, " +
        " username, notification_email, password_hash, pin_hash, must_change_password, is_active) " +
        "VALUES " +
        "(@id, @tenant_id, @position_id, @store_id, @first_name, @last_name, " +
        " @username, @notification_email, @password_hash, @pin_hash, @must_change_password, TRUE)";

    // ─────────────── Oxu sorğuları ─────────────── //

    /// <summary>
    /// Rol kodundan <c>position_id</c>. Sütunun adı <c>code</c>-dur (<c>role_code</c> DEYİL —
    /// snapshot-da belə sütun yoxdur). Yeni tenant-in öz sətri hələ yoxdursa qlobal
    /// (<c>tenant_id IS NULL</c>) sətir götürülür; varsa tenant-ə məxsus olan üstündür.
    /// </summary>
    public const string SelectPositionIdByCodeSql =
        "SELECT id FROM kompasos.positions " +
        "WHERE code = @code AND (tenant_id IS NULL OR tenant_id = @tenant_id) " +
        "ORDER BY tenant_id NULLS LAST LIMIT 1";

    /// <summary>
    /// Verilmiş cədvəlin <c>tenant_id</c> FK-sının HƏDƏF cədvəlini canlı kataloqdan oxuyur.
    /// Lövbər cədvəlini TƏXMİN ETMƏMƏK üçün: hədəf gözlənilməzdirsə provisioning
    /// dayanır və logda faktiki adı yazır (fail-silent qadağandır).
    /// </summary>
    /// <remarks>
    /// Ad <c>nspname||'.'||relname</c> ilə qurulur, <c>regclass::text</c> ilə YOX: sonuncu
    /// <c>search_path</c>-dən asılı olaraq sxem prefiksini atır və müqayisə səssizcə uğursuz olardı.
    /// </remarks>
    public const string SelectTenantFkTargetSql =
        "SELECT n.nspname || '.' || cl.relname " +
        "FROM pg_constraint c " +
        "JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = ANY (c.conkey) " +
        "JOIN pg_class cl ON cl.oid = c.confrelid " +
        "JOIN pg_namespace n ON n.oid = cl.relnamespace " +
        "WHERE c.conrelid = @table::regclass AND c.contype = 'f' AND a.attname = 'tenant_id' " +
        "LIMIT 1";

    // ─────────────── Validasiya (DB CHECK-lərinin güzgüsü) ─────────────── //

    // `chk_employee_username`: ^[a-z0-9][a-z0-9._-]{2,31}$ (citext → hərf registri fərq etmir).
    private static readonly Regex UsernameRe =
        new("^[a-z0-9][a-z0-9._-]{2,31}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // `chk_employee_notification_email` / `chk_tenant_company_contact_email` /
    // `tenants_contact_email_check` — üçü də eyni ifadədir.
    private static readonly Regex EmailRe =
        new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.CultureInvariant);

    /// <summary>DB CHECK-i pozmadan əvvəl yerli yoxlama — 23514 əvəzinə oxunaqlı mesaj verə bilək.</summary>
    public static bool IsValidUsername(string? username) =>
        !string.IsNullOrWhiteSpace(username) && UsernameRe.IsMatch(username);

    /// <summary>DB-nin e-poçt CHECK-i ilə eyni ifadə.</summary>
    public static bool IsValidEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email) && EmailRe.IsMatch(email);

    /// <summary>
    /// «Ad Soyad» → (<c>first_name</c>, <c>last_name</c>). Boşluq yoxdursa soyad boş qalır —
    /// hər ikisi NOT NULL olduğu üçün <c>null</c> qaytarmaq olmaz.
    /// </summary>
    public static (string First, string Last) SplitFullName(string? fullName)
    {
        var t = (fullName ?? string.Empty).Trim();
        if (t.Length == 0) return (string.Empty, string.Empty);
        var i = t.IndexOf(' ');
        return i < 0 ? (t, string.Empty) : (t[..i], t[(i + 1)..].Trim());
    }

    // ─────────────── Lisenziya açarı ─────────────── //

    /// <summary>Səhv oxunan simvollar (0/O, 1/I/L) çıxarılıb — açar əl ilə köçürülür.</summary>
    private const string KeyAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    /// <summary>
    /// `KOM-XXXX-XXXX-XXXX-XXXX` formatında kriptoqrafik təsadüfi açar.
    /// Operator açarı əvvəlcədən vermirsə (env <c>KOMPASOS_PROVISION_LICENSE_KEY</c>)
    /// bu yaradılır və <c>provision-tenant.result</c>-a AÇIQ yazılır — əks halda müştəri
    /// öz lisenziya açarını heç vaxt görməzdi.
    /// </summary>
    public static string GenerateLicenseKey()
    {
        var sb = new StringBuilder("KOM");
        for (var g = 0; g < 4; g++)
        {
            sb.Append('-');
            for (var i = 0; i < 4; i++)
                sb.Append(KeyAlphabet[RandomNumberGenerator.GetInt32(KeyAlphabet.Length)]);
        }
        return sb.ToString();
    }

    /// <summary>
    /// <c>license_tenants.license_key_hash</c> üçün SHA-256 (lowercase hex).
    /// Açarın özü <c>kompasos</c> sxemində SAXLANMIR — orada yalnız hash var;
    /// düz mətn yalnız vendor reyestrindədir (<c>vendor.tenants.license_key</c>).
    /// </summary>
    public static string HashLicenseKey(string licenseKey)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(licenseKey ?? string.Empty));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
