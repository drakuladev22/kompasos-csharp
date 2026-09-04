using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Domain.Integrations;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 7 / FAZA 6 Y-44 — 1C mənbəyinin nazik örtüyü (Strategy: Http / Com / File).
///
/// <para>
/// <b>Port SERVER-başınadır, tenant-başına DEYİL.</b> Köhnə imza
/// (<c>SyncSalesPointsAsync(tenantId)</c>) vəziyyətsiz idi və 1C dizaynına uyğun gəlmirdi:
/// bir kirayəçinin bir neçə 1C serveri ola bilər, hər birinin ÖZ kursoru var və satıcı
/// ID-ləri yalnız öz serveri daxilində unikaldır. Tenant-başına imza kursoru saxlaya
/// bilmədiyi üçün ya hər dövrdə bütün tarixi çəkərdi, ya da sənəd atlayardı.
/// </para>
/// </summary>
public interface IOneCConnector
{
    /// <summary>Bu konnektor tipinin qısa adı: <c>"Http"</c>, <c>"Com"</c>, <c>"File"</c>.</summary>
    string TypeCode { get; }

    /// <summary>
    /// Bağlantını yoxlayır və KONKRET texniki səbəb qaytarır.
    /// <para>
    /// Uğursuzluqda mesaj göstərici olmalıdır («Server cavab vermir», «İstifadəçi adı və ya
    /// şifrə səhvdir», «Qovluq tapılmadı») — ümumi «xəta baş verdi» QADAĞANDIR: operator
    /// nəyi düzəldəcəyini bilməlidir.
    /// </para>
    /// </summary>
    Task<OneCConnectionTest> TestConnectionAsync(
        OneCServerConnection connection, CancellationToken ct = default);

    /// <summary>
    /// Kursordan SONRAKI keçirilmiş satış sənədlərini gətirir (bir səhifə).
    /// <para>
    /// Sərhəd saniyəsinin süzülməsi ÇAĞIRANIN işidir
    /// (<see cref="SyncCursor.NewRecords"/>) — konnektor yalnız 1C-nin dediyini qaytarır.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<OneCSaleRecord>> FetchSalesAsync(
        OneCServerConnection connection, SyncCursor cursor, int pageSize,
        CancellationToken ct = default);
}

/// <summary>
/// Bir 1C serverinə bağlanmaq üçün DEŞİFRƏ OLUNMUŞ konfiqurasiya.
///
/// <para>
/// <b>Parol burada plain-text-dir və bu qəsdəndir:</b> tip yalnız yaddaşda yaşayır, DB-yə
/// və loga heç vaxt düşmür (<see cref="ToString"/> onu maskalayır). Şifrələnmiş formada
/// saxlasaydıq hər konnektor öz deşifrəsini yazardı — üç nüsxə açar idarəetməsi.
/// </para>
/// </summary>
public sealed record OneCServerConnection(
    Guid ServerId,
    Guid TenantId,
    string ServerName,
    string Host,
    int Port,
    bool UseHttps,
    string Infobase,
    string Username,
    string Password,
    OneCDocumentMapping Mapping)
{
    /// <summary>Parol loga sızmasın deyə maskalanır — diaqnostika mətnləri bu tipi çap edir.</summary>
    public override string ToString()
        => $"OneCServerConnection {{ ServerId = {ServerId}, ServerName = {ServerName}, "
           + $"Host = {Host}, Port = {Port}, Infobase = {Infobase}, Username = {Username}, "
           + "Password = *** }}";
}

/// <summary>
/// Bağlantı testinin nəticəsi.
/// </summary>
/// <param name="Ok">Bağlantı quruldumu.</param>
/// <param name="MessageAz">Operatora göstərilən səbəb — ümumi «xəta» DEYİL.</param>
/// <param name="Detail">Texniki mətn — YALNIZ log üçün (host/istifadəçi adı sızdıra bilər).</param>
/// <param name="ElapsedMs">Ölçülən müddət.</param>
public sealed record OneCConnectionTest(bool Ok, string MessageAz, string? Detail, long ElapsedMs);

/// <summary>
/// FAZA 6 / Y-44 — satış sənədinin işçi/mağazaya bağlanması üçün axtarışlar.
///
/// <para>
/// Ayrıca port kimi təyin olunub ki, uyğunlaşma qaydası DB-siz test edilə bilsin — bölmə 6
/// qaydası dəyişəndə sorğu qatına toxunmaq lazım gəlmir.
/// </para>
/// </summary>
public interface IOneCMatchDirectory
{
    /// <summary><c>store_server_mapping</c> üzrə 1C mağaza kodunu həll edir.</summary>
    Task<Guid?> StoreForAsync(TenantScope scope, Guid serverId, string storeCode, CancellationToken ct = default);

    /// <summary><c>employees.one_c_seller_id</c> üzrə DƏQİQ uyğunluq.</summary>
    Task<Guid?> EmployeeBySellerCodeAsync(TenantScope scope, Guid storeId, string sellerCode, CancellationToken ct = default);

    /// <summary>Mağazanın AKTİV işçiləri — ad fallback-ı yalnız bunların arasında axtarır.</summary>
    Task<IReadOnlyList<(Guid EmployeeId, string FullName)>> EmployeesInStoreAsync(
        TenantScope scope, Guid storeId, CancellationToken ct = default);
}

/// <summary>
/// FAZA 6 / Y-44 — <c>kompasos.sales_transactions</c> yazı portu.
/// </summary>
public interface ISalesTransactionRepository
{
    /// <summary>
    /// Sənədləri İDEMPOTENT yazır.
    ///
    /// <para>
    /// <b>Təkrar sənəd XƏTA DEYİL</b> — DB-dəki <c>UNIQUE (server_id, one_c_document_id)</c>
    /// üzrə <c>ON CONFLICT DO NOTHING</c> tətbiq olunur. Sərhəd saniyəsi qaydası nə qədər
    /// düzgün olsa da, şəbəkə təkrarı və ya yenidən başladılan dövr eyni sənədi gətirə
    /// bilər; onu xəta saymaq sinxronizasiyanı dayandırardı, üstünə yazmaq isə əl ilə
    /// edilmiş təyinatı SİLƏRDİ.
    /// </para>
    /// </summary>
    /// <returns>ƏSLİNDƏ əlavə olunan sətir sayı (təkrarlar sayılmır).</returns>
    Task<int> InsertBatchAsync(
        TenantScope scope, Guid serverId, IReadOnlyList<MatchedSale> sales, CancellationToken ct = default);
}

/// <summary>
/// FAZA 6 / Y-44 — bir serverin sinxronizasiya kursorunun saxlanması
/// (<c>erp_servers.sync_cursor_at</c> + <c>sync_cursor_document_ids</c>).
/// </summary>
public interface IErpSyncCursorStore
{
    Task<SyncCursor> LoadAsync(TenantScope scope, Guid serverId, CancellationToken ct = default);

    /// <summary>
    /// Kursoru yazır. <b>Sənədlər yazıldıqdan SONRA çağırılmalıdır</b> — əks halda
    /// kursor irəliləyər, sənədlər isə itərdi.
    /// </summary>
    Task SaveAsync(TenantScope scope, Guid serverId, SyncCursor cursor, CancellationToken ct = default);

    /// <summary>Uğurlu dövrü qeyd edir (<c>last_successful_sync</c>, <c>consecutive_failures = 0</c>).</summary>
    Task MarkSuccessAsync(TenantScope scope, Guid serverId, DateTimeOffset at, CancellationToken ct = default);

    /// <summary>Uğursuz dövrü qeyd edir (<c>last_error</c>, <c>consecutive_failures + 1</c>).</summary>
    Task MarkFailureAsync(TenantScope scope, Guid serverId, string error, DateTimeOffset at, CancellationToken ct = default);
}

/// <summary>
/// Uyğunlaşdırılmış satış — <c>sales_transactions</c> sətrinə birbaşa çevrilir.
/// </summary>
/// <param name="Confidence">
/// <c>Unassigned</c> və <c>LowConfidenceMatch</c> «Şübhəli/Təyin olunmamış» növbəsinə düşür.
/// </param>
/// <param name="Reason">
/// NİYƏ belə qərar verildi — növbədə insan bu mətni oxuyur. Boş buraxmaq «sistem nə fikirləşdi?»
/// sualını cavabsız qoyardı.
/// </param>
public sealed record MatchedSale(
    OneCSaleRecord Record,
    Domain.SalesReview.MatchConfidence Confidence,
    Guid? EmployeeId,
    Guid? StoreId,
    string Reason);
