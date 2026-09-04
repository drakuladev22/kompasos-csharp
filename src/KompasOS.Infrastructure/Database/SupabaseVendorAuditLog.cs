using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Vendor;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// <see cref="IVendorAuditLog"/>-un <c>vendor.vendor_audit_logs</c> üzərində implementasiyası —
/// Master License Panel-in UZAQ (vendor tərəfli) audit yolu.
///
/// <para>
/// <b>Niyə <see cref="SupabaseRootControlTenantDirectory"/> naxışı, <c>VendorDataSource</c> YOX:</b>
/// <c>VendorDataSource</c> ayrıca <c>VENDOR_DB_DSN</c> / <c>%PROGRAMDATA%\KompasOS\vendor.dsn</c>
/// tələb edir; bu quraşdırmada belə DSN provision olunmayıb və <c>vendor</c> sxemi tenant DSN-in
/// göstərdiyi EYNİ fiziki bazada yaşayır (schema-snapshot.json ilə təsdiqləndi — orada
/// <c>vendor.tenants</c>, <c>vendor.vendor_accounts</c>, <c>vendor.vendor_audit_logs</c> var).
/// <c>VendorDataSource</c> seçilsəydi hər Master əməliyyatı «DSN tapılmadı» istisnası ilə düşərdi,
/// yəni panel işləməzdi. Eyni səbəbdən <c>vendor.tenants</c>-ı oxuyan
/// <see cref="SupabaseRootControlTenantDirectory"/> də tenant DSN-i işlədir.
/// </para>
///
/// <para>
/// ⚠️ <b>Tenant scope TƏTBİQ EDİLMİR.</b> Vendor sxemi cross-tenant-dır — burada
/// <c>OpenScopedAsync(tenantScope)</c> / RLS GUC qurmaq YANLIŞ olardı: sətirlərin
/// <c>tenant_id</c> sütunu yoxdur və scope qoyulsa audit yazısı özünü bir tenant-a
/// bağlamış olardı.
/// </para>
///
/// <para>
/// Təsdiqlənmiş sxem (schema-snapshot.json):
/// <code>
///   vendor.vendor_audit_logs(
///       id                uuid NOT NULL DEFAULT gen_random_uuid(),   -- PK
///       vendor_account_id uuid NULL,     -- FK → vendor.vendor_accounts(id)
///       action            text NOT NULL,
///       target_tenant_id  uuid NULL,     -- index: (target_tenant_id, occurred_at DESC)
///       old_value         jsonb NULL,
///       new_value         jsonb NULL,
///       reason            text NULL,
///       occurred_at       timestamptz NOT NULL DEFAULT now())
/// </code>
/// </para>
///
/// <para>
/// <b>IMMUTABLE = YALNIZ INSERT.</b> Bu sinifdə UPDATE/DELETE yolu QƏSDƏN yoxdur və əlavə
/// edilməməlidir. Sətri düzəltmək yolu ancaq YENİ sətir yazmaqdır.
/// </para>
///
/// <para>
/// <b><c>vendor_account_id</c> və FK riski.</b> Portun verdiyi <c>masterActorId</c> Master
/// aktorunun id-sidir (<c>vendor.master_actors</c> anlayışı) — onun <c>vendor.vendor_accounts</c>
/// sətri OLMAYA BİLƏR. Birbaşa yazsaydıq FK pozuntusu (23503) hər Master əməliyyatını sındırardı;
/// «sükutla at» isə QADAĞANDIR. Ona görə sütun skalyar alt-sorğu ilə doldurulur: uyğun hesab
/// varsa id yazılır, yoxdursa NULL düşür — LAKİN aktorun kimliyi İTMİR, o, HƏMİŞƏ
/// <c>reason</c> sütununda <c>master_actor=…</c> kimi saxlanılır. <c>masterActorId</c> null
/// gəldikdə (sistem əməliyyatı) sütun NULL, <c>reason</c> isə <c>master_actor=(sistem)</c> olur —
/// sütun onsuz da NULLABLE-dır, ona görə heç nə uydurulmur.
/// </para>
///
/// <para>
/// <b><c>target_tenant_id</c> niyə NULL qalır.</b> Port müqaviləsi (<see cref="IVendorAuditLog"/>)
/// yalnız <c>action</c> mətnini və aktoru daşıyır — tenant id-si sərbəst formalı action sətrinin
/// içindədir (<c>master.status.changed:{status}:{tenantId}</c>). Onu parse edib sütuna yazmaq
/// <c>master.status.invalid:{ex.Message}</c> kimi hallarda SƏHV tenant-ı möhürləyə bilər, sətir isə
/// immutable-dır — düzəldilə bilməz. NULL qoymaq geri qaytarıla biləndir (action mətni tamdır),
/// səhv atribusiya isə yox. Sütunun düzgün dolması üçün port imzasına <c>targetTenantId</c>
/// əlavə edilməlidir — bu, Core-un qərarıdır (domain-logic-porter).
/// </para>
///
/// <para>
/// <b>Uğursuzluq FAIL-LOUD-dur.</b> <c>MasterLicensePanelUseCase.WriteDualAuditAsync</c> uzaq
/// audit-i yerli audit-dən ƏVVƏL çağırır və istisnanı UDMUR — əməliyyat geri qayıdır. Bu sinif
/// həmin müqaviləyə uyur: DSN yoxdursa da, yazı düşürsə də istisna YUXARIYA buraxılır.
/// <see cref="SupabaseAuditLog"/>-dakı «bootstrap-da yumşaq deqradasiya» qolu BURADA YOXDUR —
/// Master paneli yalnız konfiqurasiya tamamlandıqdan sonra açılır, ona görə audit boşluğu üçün
/// heç bir legitim səbəb qalmır.
/// </para>
/// </summary>
public sealed class SupabaseVendorAuditLog : IVendorAuditLog
{
    /// <summary>
    /// Yeganə yazı sorğusu — APPEND-ONLY. Test bunu kilidləyir: cədvəl/sütun adları,
    /// <c>occurred_at</c>-in server saatı (<c>now()</c>) olması və UPDATE/DELETE-in olmaması.
    /// </summary>
    public const string InsertSql = @"
INSERT INTO vendor.vendor_audit_logs (id, vendor_account_id, action, reason, occurred_at)
VALUES (
    gen_random_uuid(),
    (SELECT va.id FROM vendor.vendor_accounts va WHERE va.id = @actor),
    @action,
    @reason,
    now())";

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseVendorAuditLog> _log;

    public SupabaseVendorAuditLog(IConfigManager config, ILogger<SupabaseVendorAuditLog> log)
    {
        _config = config;
        _log = log;
    }

    /// <summary>
    /// Aktorun kimliyini <c>reason</c> sütunu üçün mətnə çevirir. Public-dir ki, test
    /// «aktor heç vaxt itmir» invariantını sətir səviyyəsində yoxlaya bilsin.
    /// </summary>
    public static string DescribeActor(Guid? masterActorId) =>
        masterActorId is null || masterActorId == Guid.Empty
            ? "master_actor=(sistem)"
            : $"master_actor={masterActorId.Value:D}";

    /// <inheritdoc />
    public async Task WriteImmutableAsync(string action, Guid? masterActorId, CancellationToken ct = default)
    {
        // `action` sütunu NOT NULL — boş sətir audit izini mənasız edərdi, ona görə erkən rədd.
        if (string.IsNullOrWhiteSpace(action))
            throw new ArgumentException("Vendor audit sətri üçün `action` boş ola bilməz.", nameof(action));

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Vendor audit yazıla bilmədi — verilənlər bazası bağlantısı (Postgres DSN) " +
                "konfiqurasiya olunmayıb. Master əməliyyatları audit-siz icra oluna bilməz.");

        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(InsertSql, conn);
        cmd.Parameters.Add("@actor", NpgsqlDbType.Uuid).Value =
            masterActorId is null || masterActorId == Guid.Empty ? DBNull.Value : masterActorId.Value;
        cmd.Parameters.Add("@action", NpgsqlDbType.Text).Value = action;
        cmd.Parameters.Add("@reason", NpgsqlDbType.Text).Value = DescribeActor(masterActorId);

        try
        {
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedTable
                                                       or PostgresErrorCodes.InvalidSchemaName)
        {
            throw new InvalidOperationException(
                "`vendor.vendor_audit_logs` cədvəli tapılmadı — vendor sxemi qurulmayıb və ya " +
                "miqrasiya tətbiq edilməyib. Master əməliyyatı audit-siz tamamlana bilməz.", ex);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedColumn)
        {
            throw new InvalidOperationException(
                "`vendor.vendor_audit_logs` cədvəlində gözlənilən sütunlar " +
                "(vendor_account_id, action, reason, occurred_at) yoxdur — sxem gözlənilən versiyada deyil.", ex);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            throw new InvalidOperationException(
                "`vendor.vendor_audit_logs` cədvəlinə yazmaq üçün icazə yoxdur (RLS və ya rol " +
                "məhdudiyyəti) — vendor açarı ilə qoşulduğunuzu yoxlayın.", ex);
        }

        // Uğurlu yazı da izlənilir: uzaq audit yolunun İŞLƏDİYİ app.log-dan görünməlidir,
        // əks halda «heç bir xəta yoxdur» ilə «heç nə yazılmır» eyni görünərdi.
        _log.LogInformation("Vendor audit yazıldı: {Action} ({Actor})", action, DescribeActor(masterActorId));
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }
}
