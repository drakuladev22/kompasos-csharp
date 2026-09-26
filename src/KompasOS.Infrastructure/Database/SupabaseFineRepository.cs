using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 4, 6 — <see cref="IFineRepository"/> tenant DB üzərində. Sütun adları
/// Python versiyasının HƏQİQİ <c>fines</c>/<c>fine_appeals</c> sxeması ilə eynidir
/// (bax <c>src/infrastructure/persistence/repositories.py::PostgresFineRepository</c>)
/// — hər iki port EYNİ Postgres bazasını paylaşır (CLAUDE.md §7), C# tərəf miqrasiya
/// yaratmır, yalnız mövcud cədvələ oxuyub-yazır.
/// <para>
/// <b><c>original_amount</c> niyə yoxdur:</b> <c>fines</c> cədvəlində belə sütun
/// YOXDUR (Python sxemasında da yoxdur) — bərpa olunan aqreqatda
/// <see cref="Fine.OriginalAmount"/> həmişə DB-dəki CARİ <c>amount</c>-a bərabər olur.
/// Bu, bu port tərəfindən yaradılan qüsur DEYİL, Python <c>fine_from_row</c>-un HƏRFİ
/// eyni davranışıdır.
/// </para>
/// <para>
/// <b><c>appeal_window_hours</c> niyə oxunmur/yazılmır:</b> sütun cədvəldə yoxdur —
/// nəşr anında hesablanmış NƏTİCƏ (<c>appeal_window_closes_at</c>) tək mənbədir.
/// Bərpa olunan aqreqat <see cref="Fine.DefaultAppealWindowHours"/> ilə doğulur, bunun
/// TƏSİRİ yoxdur, çünki <c>AppealWindowClosesAt</c> bərpadan SONRA üzərinə yazılır.
/// </para>
/// </summary>
public sealed class SupabaseFineRepository : TenantScopedRepositoryBase, IFineRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseFineRepository> _log;

    public SupabaseFineRepository(IConfigManager config, ILogger<SupabaseFineRepository> log)
    {
        _config = config;
        _log = log;
    }

    // Naxış: SupabaseEmployeeCredentialsStore ilə EYNİ lazy-source qapısı.
    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    /// <summary>
    /// Cədvəl + <c>attendance_record_id</c> sütununun mövcudluğunu BİR sorğu ilə yoxlayır və
    /// nümunə başına keşləyir. Cədvəl yoxdursa açıq runtime xətası atır — bu, TODO deyil, DDL
    /// çatışmazlığının ETİRAFIDIR (CLAUDE.md: placeholder qadağandır, amma mənalı runtime xəta
    /// icazəlidir).
    /// <para>
    /// <b>Niyə sütun probu:</b> <c>attendance_record_id</c>
    /// <c>installer/migrations/001-late-arrival-fine.sql</c> ilə gəlir və həmin miqrasiya GERİ
    /// QAYTARILMAYAN produksiya dəyişikliyidir — istifadəçi onu ÖZ vaxtında icra edir. Sütun
    /// sorğuda şərtsiz seçilsəydi, miqrasiyadan əvvəl <c>42703 column does not exist</c> BÜTÜN
    /// cərimə ekranlarını çökdürərdi (icmal, aylıq icmal, ixrac, işçi kartı) — yəni miqrasiya
    /// məcburi ön-şərtə çevrilərdi. İndi proqram miqrasiyadan ƏVVƏL də işləyir (işə gecikmə
    /// cəriməsi olmadan), SONRA isə kod dəyişikliyi olmadan tam funksiyaya keçir.
    /// </para>
    /// </summary>
    /// <returns><c>attendance_record_id</c> sütunu mövcuddurmu.</returns>
    private async Task<bool> EnsureSchemaAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        // Volatile.Read: `bool?` sahəsi iki sahəli struct-dır və atomik yazılmır — paralel
        // sorğular arasında parçalanmış oxu nəzəri olaraq mümkündür. `int` ilə keş atomikdir.
        var cached = Volatile.Read(ref _schemaProbe);
        if (cached != SchemaUnknown) return cached == SchemaWithAttendanceColumn;

        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'fines'),
                     " + AttendanceColumnExistsSql, conn);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await r.ReadAsync(ct).ConfigureAwait(false);
        var tableExists = r.GetBoolean(0);
        var hasAttendanceColumn = r.GetBoolean(1);

        if (!tableExists)
            throw new NotSupportedException(
                "kompasos.fines cədvəli mövcud deyil — DDL-i tətbiq et (baza Python quraşdırıcısı ilə idarə olunur, CLAUDE.md §7).");

        Volatile.Write(ref _schemaProbe,
            hasAttendanceColumn ? SchemaWithAttendanceColumn : SchemaWithoutAttendanceColumn);
        return hasAttendanceColumn;
    }

    private const int SchemaUnknown = 0;
    private const int SchemaWithAttendanceColumn = 1;
    private const int SchemaWithoutAttendanceColumn = 2;
    private int _schemaProbe = SchemaUnknown;

    /// <summary>Sxem sualının TƏK mənbəyi — <see cref="ProbeAttendanceColumnAsync"/> və
    /// <see cref="EnsureSchemaAsync"/> eyni ifadəni paylaşır.</summary>
    private const string AttendanceColumnExistsSql =
        @"EXISTS (SELECT 1 FROM information_schema.columns
                   WHERE table_schema = 'kompasos' AND table_name = 'fines'
                     AND column_name  = 'attendance_record_id')";

    /// <summary>
    /// Keşsiz xam prob — <see cref="SupabaseMonthlyReportFactsProvider"/> öz bağlantısı və öz
    /// keşi ilə istifadə edir. Sorğunu orada təkrar yazmaq sxem sualının İKİNCİ nüsxəsini
    /// yaradardı; miqrasiya adı dəyişəndə biri sükutla köhnə qalardı.
    /// </summary>
    internal static async Task<bool> ProbeAttendanceColumnAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT " + AttendanceColumnExistsSql, conn);
        return (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    /// <summary><c>has_open_appeal</c> — SAXLANILAN sütun DEYİL, <c>fine_appeals.status</c>-un
    /// TÖRƏMƏSİ (Python <c>_UNDECIDED_APPEAL_EXISTS</c> ilə eyni EXISTS şərti, M-6): <c>PENDING</c>
    /// və <c>EXPIRED</c> hər ikisi QƏRARSIZ sayılır — <c>EXPIRED</c> "rədd" demək deyil, HR-ın
    /// gecikməsidir, ona görə cərimə yenə mübahisəli qalır.</summary>
    private const string SelectColumnsPrefix = @"
        SELECT f.id, f.tenant_id, f.employee_id, f.store_id, f.source, f.fine_type_id,
               f.leave_request_id, f.amount, f.issued_by, f.photo_evidence_url,
               f.status, f.published_at, f.reviewed_by, f.review_decision_reason,
               f.reversed_by, f.reversed_at, f.reversal_reason,
               f.appeal_window_closes_at, f.exported_period, f.review_batch_id,
               f.idempotency_key, f.created_at,
               EXISTS (SELECT 1 FROM kompasos.fine_appeals fa
                       WHERE fa.fine_id = f.id AND fa.status IN ('PENDING', 'EXPIRED')) AS has_open_appeal,
               ";

    private const string SelectColumnsSuffix = @"
        FROM kompasos.fines f";

    /// <summary>
    /// Sütun MÖVCUD deyilsə onun yerinə <c>NULL::uuid</c> seçilir — sütun siyahısından
    /// ÇIXARILMIR. <b>Bu qərar <see cref="ReadFine"/>-ı toxunulmaz saxlayır:</b> həmin metod
    /// ORDİNAL-bağlıdır (<c>r.GetGuid(23)</c>) və sütun sadəcə atılsaydı, ordinal sıra
    /// sürüşərdi. İki variant yalnız BU İFADƏ ilə fərqlənir; qalan hər şey eyni sabitlərdən
    /// qurulur, yəni ordinal sabitliyi struktur olaraq zəmanətlidir (test bunu kilidləyir).
    /// </summary>
    internal const string AttendanceColumnPresentExpr = "f.attendance_record_id";
    internal const string AttendanceColumnMissingExpr = "NULL::uuid AS attendance_record_id";

    /// <remarks><c>internal</c> (əvvəl <c>private const SelectColumns</c>):
    /// <see cref="SupabaseMonthlyReportFactsProvider"/> eyni sətir formasını oxuyur. Sorğunu
    /// orada təkrar yazmaq <c>has_open_appeal</c> EXISTS şərtinin İKİNCİ nüsxəsini yaradardı —
    /// biri dəyişəndə digəri sükutla köhnə qalardı.</remarks>
    internal static string SelectColumnsFor(bool hasAttendanceColumn) =>
        hasAttendanceColumn ? SelectColumnsWithAttendance : SelectColumnsWithoutAttendance;

    private static readonly string SelectColumnsWithAttendance =
        SelectColumnsPrefix + AttendanceColumnPresentExpr + SelectColumnsSuffix;

    private static readonly string SelectColumnsWithoutAttendance =
        SelectColumnsPrefix + AttendanceColumnMissingExpr + SelectColumnsSuffix;

    // ─────────────── YAZI sorğusu (sütundan asılı iki variant) ───────────────
    //
    // Oxu yolundan FƏRQLİ olaraq burada sütun sadəcə SİYAHIDAN ÇIXARILIR (`NULL` yazılmır):
    // INSERT-də ordinal problemi yoxdur, parametrlər adla bağlanır. Sütun yoxdursa həmin
    // cərimənin mənbəyi onsuz da `AUTO_LATE_ARRIVAL` ola bilməz (yuxarıdakı fail-loud qapı).

    /// <summary>
    /// <b>Y-30 — <c>evidence_upload_status</c> NİYƏ SİYAHIYA ƏLAVƏ EDİLDİ:</b> sütunun DB
    /// defoltu <c>'SYNCED'</c>-dir. Siyahıda olmadığı müddətdə fotolu MANUAL_CAMERA cəriməsi
    /// — şəkli hələ diskdə, yükləmə növbəsində gözləyərkən — bazada dərhal «yükləndi» kimi
    /// doğulurdu. Nəticədə <see cref="SupabaseFineEvidenceSyncReader"/>-in status yarısı
    /// HEÇ VAXT işə düşməzdi və «sübutsuz pul kəsintisi» qapısı yazılmış, testlənmiş, amma
    /// İSTEHSALATDA HƏRƏKƏTSİZ qalardı.
    /// </summary>
    private const string SaveColumnsCore =
        @"id, tenant_id, employee_id, store_id, source, fine_type_id,
          leave_request_id, amount, fine_date, issued_by, photo_evidence_url,
          evidence_upload_status,
          status, published_at, reviewed_by, review_decision_reason,
          reversed_by, reversed_at, reversal_reason, appeal_window_closes_at,
          exported_period, review_batch_id, idempotency_key";

    /// <summary>
    /// ÜÇ sütun da enum tipindədir və hər üçü AÇIQ cast tələb edir: <c>source</c>
    /// (<c>kompasos.fine_source</c>), <c>status</c> (<c>kompasos.fine_status</c>),
    /// <c>evidence_upload_status</c> (<c>kompasos.sync_status</c>). Mətn parametrinin enum
    /// sütununa MƏNİMSƏMƏ cast-ı PostgreSQL-də yoxdur — yalnız AÇIQ cast qanunidir.
    /// <c>PostgresUploadOwnerLinkWriter.WriteFineAsync</c> eyni formanı işlədir.
    ///
    /// <para>
    /// <b>Nə sınmışdı (ölçüldü 2026-09-22, real bazada).</b> Cast yalnız
    /// <c>@evidenceUploadStatus</c>-a qoyulmuşdu; <c>@source</c> və <c>@status</c> mətn kimi
    /// gedirdi. Nəticədə HƏR manual cərimə yazılışı
    /// <c>42804: column "source" is of type fine_source but expression is of type text</c>
    /// ilə dayanırdı — yəni funksiya canlı sxemdə ÜMUMİYYƏTLƏ işləmirdi. Vahid testlər
    /// bunu tuta bilmirdi, çünki in-memory adapter enum tipi tanımır; qüsur yalnız real
    /// bazaya yazanda görünür.
    /// </para>
    ///
    /// <para>
    /// <c>ON CONFLICT</c> bəndi dəyərləri <c>EXCLUDED</c>-dən götürdüyü üçün bu iki cast
    /// həm INSERT, həm UPDATE yolunu birlikdə düzəldir.
    /// </para>
    /// </summary>
    private const string SaveValuesCore =
        @"@id, @tenantId, @employeeId, @storeId,
          @source::kompasos.fine_source, @fineTypeId,
          @leaveRequestId, @amount, @fineDate, @issuedBy, @photoEvidenceUrl,
          @evidenceUploadStatus::kompasos.sync_status,
          @status::kompasos.fine_status, @publishedAt, @reviewedBy, @reviewDecisionReason,
          @reversedBy, @reversedAt, @reversalReason, @appealWindowClosesAt,
          @exportedPeriod, @reviewBatchId, @idempotencyKey";

    /// <summary><c>attendance_record_id</c> BURADA QƏSDƏN yoxdur — <c>leave_request_id</c> kimi
    /// DƏYİŞMƏZ bağdır: mövcud cərimənin sübut mənbəyi yenidən yazılmamalıdır.
    /// <para>
    /// <b>Y-30 — <c>evidence_upload_status</c> DA QƏSDƏN YOXDUR, bu MÜTLƏQ vacibdir:</b>
    /// sütunu <c>SYNCED</c>-ə keçirən yeganə yer yükləmə axınıdır
    /// (<c>PostgresUploadOwnerLinkWriter.WriteFineAsync</c>, <c>evidence_drive_file_id</c> ilə
    /// EYNİ <c>UPDATE</c>-də). Aqreqatda «yükləmə vəziyyəti» sahəsi YOXDUR, ona görə
    /// <c>EXCLUDED.evidence_upload_status</c> həmişə yaradılış qaydasından — yəni hələ də
    /// dolu olan <see cref="Fine.PhotoEvidenceUrl"/>-dan — <c>PENDING</c> hesablayardı.
    /// Ardıcıllıq belə olardı: şəkil yüklənir → <c>SYNCED</c> → HR nəşr edir →
    /// <c>SaveAsync</c> → status SÜKUTLA yenidən <c>PENDING</c>. Sətir bundan sonra
    /// <c>evidence_drive_file_id</c> DOLU, statusu isə <c>PENDING</c> olan ziddiyyətli hala
    /// düşər və növbəti hər əməliyyatda saxlanılardı — «əbədi PENDING» tələsi məhz budur.
    /// Sütun YALNIZ INSERT-də yazılır, sonrakı həyatı yükləmə axınına aiddir.
    /// </para></summary>
    private const string SaveConflictUpdates =
        @"amount                  = EXCLUDED.amount,
          status                  = EXCLUDED.status,
          published_at            = EXCLUDED.published_at,
          reviewed_by             = EXCLUDED.reviewed_by,
          review_decision_reason  = EXCLUDED.review_decision_reason,
          reversed_by             = EXCLUDED.reversed_by,
          reversed_at             = EXCLUDED.reversed_at,
          reversal_reason         = EXCLUDED.reversal_reason,
          appeal_window_closes_at = EXCLUDED.appeal_window_closes_at,
          exported_period         = EXCLUDED.exported_period,
          review_batch_id         = EXCLUDED.review_batch_id,
          idempotency_key         = EXCLUDED.idempotency_key";

    /// <summary>
    /// <b>FAZA 6 / K-04 — KEÇİD MATRİSİ QAPISI (last-write-wins ARADAN QALDIRILDI).</b>
    ///
    /// <para>
    /// Əvvəl <c>DO UPDATE</c> ŞƏRTSİZ idi. Ssenari: iki nəzarətçi eyni gözləyən cəriməni
    /// açır — biri «Nəşr et», digəri «Sil» seçir. İkinci yazı birincinin qərarını
    /// (<c>status</c>, <c>reviewed_by</c>, <c>review_decision_reason</c>, hətta
    /// <c>amount</c>) SÜKUTLA əvəz edirdi. Bu, işçidən PUL kəsilməsi ilə nəticələnən
    /// qərardır və izsiz dəyişməməlidir.
    /// </para>
    ///
    /// <para>
    /// <b>Qapı domenin öz keçid matrisini təkrarlayır</b> (<c>Fine.Publish</c>,
    /// <c>Fine.DiscardInReview</c>, <c>Fine.Reverse</c>, <c>Fine.MarkExported</c>) — yəni
    /// aqreqat SEÇDİYİ keçid üçün hansı ƏVVƏLKİ vəziyyəti gözləyirsə, DB də məhz onu tələb
    /// edir. Aqreqat köhnəlmiş sətir üzərində qurulubsa (başqa aktor artıq qərar verib)
    /// heç bir qol uyğun gəlmir və yazı tətbiq olunmur.
    /// </para>
    ///
    /// <list type="bullet">
    /// <item><b>İxrac möhürü</b> — <c>MarkExported</c> YALNIZ <c>exported_period</c> yazır,
    /// status DƏYİŞMİR. Formaca tanınır: gələn status saxlanılan statusla eynidir, sətir
    /// hələ ixrac olunmayıb, gələn dövr isə doludur.</item>
    /// <item><b>İlk qərar</b> — <c>PUBLISHED</c>/<c>REVERSED</c>/<c>REDUCED</c> yalnız hələ
    /// <c>PENDING_REVIEW</c> olan sətrə tətbiq edilə bilər (Publish/DiscardInReview).</item>
    /// <item><b>Nəşrdən sonrakı ləğv/azaltma</b> — <c>Reverse</c> yalnız <c>PUBLISHED</c>
    /// sətrə tətbiq olunur (etiraz və ya idarə qərarı).</item>
    /// <item><b>İdempotent təkrar</b> — Saga təkrar cəhdi eyni <c>PENDING_REVIEW</c>
    /// vəziyyətini yenidən yaza bilər (yaradılış yolunun retry-ı).</item>
    /// </list>
    ///
    /// <para>
    /// <c>REVERSED</c> sətrin özü heç bir qolda ƏVVƏLKİ vəziyyət kimi görünmür — ləğv edilmiş
    /// cərimə geri dönməzdir; <c>exported_period</c> dolu sətrin dövrü isə yalnız EYNİ dəyərlə
    /// yazıla bilər (maaşdan artıq kəsilmiş cərimə başqa dövrə köçürülməsin).
    /// </para>
    /// </summary>
    /// <remarks>Sətir sabiti <c>internal</c>-dır ki, forma testi (<c>SupabaseFineRepositorySchemaShapeTests</c>
    /// və <c>FineSaveConflictGateTests</c>) qapını sorğunun ÖZÜNDƏN oxusun — ikinci nüsxə yaradılmır.</remarks>
    internal const string SaveConflictGate = @"
        WHERE
            -- (1) İXRAC MÖHÜRÜ: status dəyişmir, yalnız `exported_period` doldurulur.
            --     Status siyahısı `FineStatusExtensions.Exportable` ilə eynidir — ləğv edilmiş
            --     sətrə ixrac dövrü möhürlənsəydi, növbəti hesabat onu «kəsilmiş» sayardı.
            (EXCLUDED.status = fines.status
             AND fines.status::text IN ('PUBLISHED', 'REDUCED')
             AND fines.exported_period IS NULL
             AND EXCLUDED.exported_period IS NOT NULL)
            -- (2) İLK QƏRAR: yalnız hələ icmal gözləyən sətrə.
            OR (EXCLUDED.status::text IN ('PUBLISHED', 'REVERSED', 'REDUCED')
                AND fines.status::text = 'PENDING_REVIEW')
            -- (3) NƏŞRDƏN SONRAKI LƏĞV/AZALTMA: yalnız nəşr olunmuş sətrə.
            OR (EXCLUDED.status::text IN ('REVERSED', 'REDUCED')
                AND fines.status::text = 'PUBLISHED')
            -- (4) İDEMPOTENT TƏKRAR: hələ qərar verilməmiş sətrin eyni vəziyyətdə yenidən yazısı.
            OR (EXCLUDED.status::text = 'PENDING_REVIEW'
                AND fines.status::text = 'PENDING_REVIEW')";

    /// <summary>
    /// Y-30 — YENİ sətrin <c>evidence_upload_status</c> başlanğıc dəyəri.
    ///
    /// <list type="bullet">
    ///   <item><b>Fotosu olan sətir → <c>PENDING</c>:</b> fayl hələ LOKAL spool-dadır
    ///     (<see cref="Fine.PhotoEvidenceUrl"/> MANUAL_CAMERA axınında yükləmə növbəsinin
    ///     açarıdır) — Drive-a çatana qədər cərimə saxlanılmalıdır.</item>
    ///   <item><b>Fotosuz sətir → <c>SYNCED</c>:</b> <c>AUTO_DELAY</c> və
    ///     <c>AUTO_LATE_ARRIVAL</c> cərimələrinin şəkli YOXDUR və olmamalıdır. Onlara
    ///     <c>PENDING</c> yazsaydıq gözlənilən heç bir yükləmə olmadığı üçün HEÇ BİR
    ///     avtomatik cərimə nəşr oluna bilməzdi — sistem tamamilə dayanardı.</item>
    /// </list>
    ///
    /// <para>
    /// <b>Niyə şərt <see cref="Fine.Source"/> DEYİL, foto SAHƏSİDİR:</b> <see cref="Fine.Issue"/>
    /// MANUAL_CAMERA üçün fotonu onsuz da MƏCBURİ edir, yəni yaradılış anında iki şərt
    /// eyniləşir. Amma sual əslində «hansı mənbədir?» yox, «gözlənilən fayl varmı?»-dır:
    /// mənbəyə bağlasaydıq, fotosuz düşən MANUAL_CAMERA sətri (məs. gələcək miqrasiya
    /// yolu ilə) heç vaxt gəlməyəcək yükləməni əbədi gözləyərdi.
    /// </para>
    ///
    /// <para>
    /// <b>Kim <c>SYNCED</c>-ə keçirir:</b> <c>PostgresUploadOwnerLinkWriter.WriteFineAsync</c> —
    /// <c>evidence_drive_file_id</c>, <c>evidence_drive_connection_id</c> və statusu BİR
    /// <c>UPDATE</c>-də yazır, yalnız baytlar Drive-a getdikdən sonra. Yəni azad etmə yolu
    /// bağlıdır: «əbədi PENDING» yalnız bu sütun upsert-in UPDATE qoluna düşsəydi yaranardı
    /// (bax <see cref="SaveConflictUpdates"/> şərhi).
    /// </para>
    /// </summary>
    /// <remarks><c>internal static</c>: canlı DB olmadan sınana bilsin.</remarks>
    internal static string EvidenceUploadStatusFor(Fine fine) =>
        string.IsNullOrWhiteSpace(fine.PhotoEvidenceUrl) ? "SYNCED" : "PENDING";

    internal static string SaveSqlFor(bool hasAttendanceColumn) =>
        hasAttendanceColumn ? SaveSqlWithAttendance : SaveSqlWithoutAttendance;

    private static readonly string SaveSqlWithAttendance = BuildSaveSql(true);
    private static readonly string SaveSqlWithoutAttendance = BuildSaveSql(false);

    private static string BuildSaveSql(bool hasAttendanceColumn) => $@"
        INSERT INTO kompasos.fines
            ({SaveColumnsCore}{(hasAttendanceColumn ? ", attendance_record_id" : string.Empty)})
        VALUES
            ({SaveValuesCore}{(hasAttendanceColumn ? ", @attendanceRecordId" : string.Empty)})
        ON CONFLICT (id) DO UPDATE SET
            {SaveConflictUpdates}
        {SaveConflictGate}";

    /// <summary>
    /// Wave 7-dən əvvəlki tenant-siz oxu. Backwards-compat üçün saxlanılır amma
    /// yeni tenant-aware overload-a <see cref="TenantScope.Root"/> ilə düşür (cross-tenant
    /// oxu vendor/master üçün bilərəkdən açıq qalır).
    /// </summary>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<Fine?> GetByIdAsync(Guid fineId, CancellationToken cancellationToken = default) =>
        GetByIdAsync(TenantScope.Root, fineId, cancellationToken);

    /// <summary>
    /// Tenant-scope-lu id-üzərindən oxu. Root scope halında (vendor cross-tenant analytics)
    /// SQL şərti <c>@tenantId::uuid IS NULL</c> ilə süzgəci ötürür — <see cref="TenantScope.IsRoot"/>
    /// true olanda parametr NULL göndərilir və planlaşdırıcı ikinci şərti short-circuit edir.
    /// Adi tenant scope halında <c>f.tenant_id = @tenantId</c> ilə fail-closed filter.
    /// </summary>
    public async Task<Fine?> GetByIdAsync(TenantScope tenantScope, Guid fineId, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;
        // Wave 8 B3: OpenScopedAsync GUC-ları (app.tenant_id / app.is_master) qurur — SQL WHERE ilə
        // ikinci qat (defense-in-depth) birgə işləyir. RLS policy əlavə olunanda kod dəyişikliyi tələb olunmur.
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        var hasAttendanceColumn = await EnsureSchemaAsync(session.Connection, cancellationToken).ConfigureAwait(false);
        // WHERE (@tenantId::uuid IS NULL OR f.tenant_id = @tenantId): Root scope halında @tenantId
        // NULL — vendor cross-tenant sorğu üçün süzgəc atılır; adi scope halında sərt filter.
        await using var cmd = new NpgsqlCommand(
            SelectColumnsFor(hasAttendanceColumn) + " WHERE f.id = @id AND (@tenantId::uuid IS NULL OR f.tenant_id = @tenantId)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = fineId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await r.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadFine(r) : null;
    }

    // Wave 8 B3-ə qədərki köhnə imza — çağırılan qol Root scope-a düşür (backwards compat).
    // Yeni kod TenantScope overload-una köçürülür; kompilyator [Obsolete] warning verir ki,
    // hələ görünməyən köhnə çağırış yerləri code-review-də tapılsın.
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<Fine?> FindByIdempotencyKeyAsync(Guid tenantId, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return FindByIdempotencyKeyAsync(scope, idempotencyKey, cancellationToken);
    }

    /// <summary>Tenant-scope-lu idempotentlik axtarışı. Root scope halında tenant süzgəci
    /// atılır — vendor cross-tenant reconciliation nadir haldadır və audit izində
    /// Master aktoru ilə birgə görünür.</summary>
    public async Task<Fine?> FindByIdempotencyKeyAsync(TenantScope tenantScope, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        var hasAttendanceColumn = await EnsureSchemaAsync(session.Connection, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumnsFor(hasAttendanceColumn) + " WHERE f.idempotency_key = @key AND (@tenantId::uuid IS NULL OR f.tenant_id = @tenantId)",
            session.Connection);
        cmd.Parameters.Add("@key", NpgsqlDbType.Uuid).Value = idempotencyKey;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await r.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadFine(r) : null;
    }

    /// <summary><c>'PENDING_REVIEW'</c> SABİT SƏTİR kimi yazılıb, parametr YOX —
    /// Python-un <c>_PENDING_REVIEW_LITERAL</c> qeydi ilə eyni səbəb: qismən indeks
    /// (<c>WHERE status = 'PENDING_REVIEW'</c>) yalnız literal predikatla uyğunlaşır,
    /// parametrləşdirilmiş <c>status = @p</c> planlaşdırıcıya bunu SÜBUT ETMİR.</summary>
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid tenantId, Guid storeId, CancellationToken cancellationToken = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return ListPendingReviewAsync(scope, storeId, cancellationToken);
    }

    public async Task<IReadOnlyList<Fine>> ListPendingReviewAsync(TenantScope tenantScope, Guid storeId, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<Fine>();
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        var hasAttendanceColumn = await EnsureSchemaAsync(session.Connection, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumnsFor(hasAttendanceColumn) + @" WHERE f.store_id = @storeId
                                 AND f.status = 'PENDING_REVIEW'
                                 AND (@tenantId::uuid IS NULL OR f.tenant_id = @tenantId)
                               ORDER BY f.created_at", session.Connection);
        cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = storeId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            list.Add(ReadFine(r));
        return list;
    }

    /// <summary>
    /// Aktorun filial dəstindəki bütün icmal gözləyən cərimələr — TƏK sorğu.
    /// <para>
    /// Filial başına ayrı sorğu (defolt interfeys yolu) seçilmədi: pooler sessiya rejimində
    /// 15 bağlantı ilə məhdudlaşır və çox-filiallı şəbəkədə icmal ekranı hər açılışda N
    /// gediş-gəliş edərdi (CLAUDE.md §7 «Ekran daxilində paralel sorğu SEÇİLMİR»).
    /// <c>@allStores</c> bayrağı <see cref="StoreScopeCategory.AllStores"/> üçündür — filial
    /// süzgəci atılır, tenant süzgəci isə qalır.
    /// </para>
    /// </summary>
    /// <summary>Forması testlə kilidlənir: tenant süzgəci (Root xaric) və filial süzgəci
    /// (AllStores xaric) HEÇ VAXT düşməməlidir.</summary>
    internal const string PendingReviewInScopeFilter = @" WHERE f.status = 'PENDING_REVIEW'
                                 AND (@allStores OR f.store_id = ANY(@storeIds))
                                 AND (@tenantId::uuid IS NULL OR f.tenant_id = @tenantId)
                               ORDER BY f.created_at";

    public async Task<IReadOnlyList<Fine>> ListPendingReviewInScopeAsync(
        StoreScope storeScope, CancellationToken cancellationToken = default)
    {
        if (storeScope is null) throw new ArgumentNullException(nameof(storeScope));
        var tenantScope = storeScope.Tenant;
        AssertTenantScope(tenantScope);
        var list = new List<Fine>();
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        var hasAttendanceColumn = await EnsureSchemaAsync(session.Connection, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumnsFor(hasAttendanceColumn) + PendingReviewInScopeFilter, session.Connection);
        cmd.Parameters.Add("@allStores", NpgsqlDbType.Boolean).Value =
            storeScope.Category == StoreScopeCategory.AllStores;
        cmd.Parameters.Add("@storeIds", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value =
            storeScope.StoreIds.ToArray();
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            list.Add(ReadFine(r));
        return list;
    }

    /// <summary>
    /// İşçiyə GÖRÜNƏN cərimələr (kiosk «Cərimələr» kartı). <c>f.status &lt;&gt; 'PENDING_REVIEW'</c>
    /// literal şərt kimi yazılıb — <see cref="ListPendingReviewAsync(TenantScope, Guid, CancellationToken)"/>
    /// ilə eyni səbəb (planlaşdırıcı literal predikatı indekslə uyğunlaşdıra bilir) və şərt
    /// SQL-də QALIR: yaddaşda <c>Where(IsVisibleToEmployee)</c> ilə süzmək bütün PENDING_REVIEW
    /// sətirlərini şəbəkədən keçirərdi — hər biri kiminsə hələ təsdiqlənməmiş cəriməsidir.
    /// <para>
    /// Sıralama <c>COALESCE(published_at, created_at) DESC</c>: işçi üçün mənalı vaxt cərimənin
    /// ONA AÇILDIĞI andır, yazıldığı an yox. <c>published_at</c> yalnız nəzəri halda NULL ola
    /// bilər (status artıq PENDING_REVIEW deyil) — COALESCE sıralamanı NULL-a görə pozmur.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<Fine>> ListVisibleForEmployeeAsync(
        TenantScope tenantScope,
        Guid employeeId,
        Guid? storeId = null,
        CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<Fine>();
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            // Boş siyahı QAYTARMIRIQ: konfiqurasiya olunmamış bağlantı «cəriməniz yoxdur»
            // kimi görünərdi. Digər metodlar (icmal siyahısı) boş qaytara bilər, çünki orada
            // boşluq «bu gün icmal yoxdur» deməkdir — burada isə işçiyə yanlış zəmanətdir.
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — cərimələr oxuna bilmədi.");

        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        var hasAttendanceColumn = await EnsureSchemaAsync(session.Connection, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            // `published_at IS NOT NULL` — `status <> 'PENDING_REVIEW'` DEYİL: icmalda
            // silinmiş sətir `REVERSED` statusu alır, amma heç vaxt nəşr olunmayıb və
            // işçiyə görünməməlidir (bax `Fine.IsVisibleToEmployee`). Bu, aşağıdakı
            // `ORDER BY COALESCE(published_at, created_at)` şərhindəki «published_at
            // yalnız nəzəri halda NULL» iddiasını da həqiqətə çevirir.
            SelectColumnsFor(hasAttendanceColumn) + @" WHERE f.employee_id = @employeeId
                                 AND f.published_at IS NOT NULL
                                 AND (@storeId::uuid IS NULL OR f.store_id = @storeId)
                                 AND (@tenantId::uuid IS NULL OR f.tenant_id = @tenantId)
                               ORDER BY COALESCE(f.published_at, f.created_at) DESC", session.Connection);
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = (object?)storeId ?? DBNull.Value;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            list.Add(ReadFine(r));
        return list;
    }

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task SaveAsync(Fine fine, CancellationToken cancellationToken = default) =>
        // Backwards-compat: köhnə çağırış yeri hələ scope ötürmür — aqreqatın öz TenantId-si
        // ilə scope qururuq. Bu, Root-a düşməkdən daha SƏRT davranışdır (uyğunlaşdırma trivial).
        SaveAsync(
            TenantScope.FromTenantId(fine.TenantId),
            fine,
            cancellationToken);

    /// <summary>
    /// <c>INSERT ... ON CONFLICT (id) DO UPDATE</c> — Python <c>PostgresFineRepository.save()</c>
    /// ilə eyni naxış. <c>created_at</c> siyahıda YOXDUR: TIME-1 zəmanəti,
    /// <c>enforce_server_created_at</c> BEFORE INSERT trigger-i onu <c>now()</c> ilə əvəzləyir
    /// (client dəyəri göndərilsə belə) — CLAUDE.md §4 "Vaxt".
    /// <para>
    /// <b>Wave 8 B3 scope yoxlaması:</b> <see cref="TenantScope.Assert"/> aqreqatın
    /// <see cref="Fine.TenantId"/>-si ilə çağıran scope-un uyğunluğunu yoxlayır (Root scope
    /// halında yoxlama sükutla keçir — vendor cross-tenant yazma bilərəkdən icazəlidir).
    /// Uyğunsuzluqda <c>TenantMismatchException</c> atılır; DB-yə heç nə yazılmır (fail-closed).
    /// </para>
    /// </summary>
    public async Task SaveAsync(TenantScope tenantScope, Fine fine, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, fine.TenantId, "fine.save");

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — cərimə yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        var hasAttendanceColumn = await EnsureSchemaAsync(session.Connection, cancellationToken).ConfigureAwait(false);

        // Sütun yoxdursa işə-gecikmə cəriməsi SÜKUTLA `NULL` ilə yazıla BİLMƏZ: mənbə bağı
        // itərdi (cərimənin sübutu qalmazdı) və DB-də `AUTO_LATE_ARRIVAL` enum dəyəri onsuz da
        // yoxdur. Açıq diaqnoz veririk — gizli uğursuzluq deyil.
        if (!hasAttendanceColumn &&
            (fine.Source == FineSource.AutoLateArrival || fine.AttendanceRecordId is not null))
        {
            throw new InvalidOperationException(
                "İşə gecikmə cəriməsi yazıla bilmədi — `kompasos.fines.attendance_record_id` sütunu " +
                "bazada yoxdur. `installer/migrations/001-late-arrival-fine.sql` miqrasiyasını " +
                "Supabase SQL Editor-da icra edin (fayl iki hissədən ibarətdir, ardıcıl icra olunur).");
        }

        await using var cmd = new NpgsqlCommand(SaveSqlFor(hasAttendanceColumn), session.Connection);

        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = fine.Id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = fine.TenantId;
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = fine.EmployeeId;
        cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = fine.StoreId;
        cmd.Parameters.Add("@source", NpgsqlDbType.Text).Value = SourceToDb(fine.Source);
        AddNullableGuid(cmd, "@fineTypeId", fine.FineTypeId);
        AddNullableGuid(cmd, "@leaveRequestId", fine.LeaveRequestId);
        cmd.Parameters.Add("@amount", NpgsqlDbType.Numeric).Value = fine.Amount.Amount;
        // `fine_date` hadisənin baş verdiyi GÜNDÜR (`issued_at`-in tarix hissəsi) — Python
        // `fine_to_params`-la eyni: aylıq icmal bu sütuna görə qruplaşır, yazılma anına (created_at) görə YOX.
        cmd.Parameters.Add("@fineDate", NpgsqlDbType.Date).Value = DateOnly.FromDateTime(fine.IssuedAt.UtcDateTime);
        AddNullableGuid(cmd, "@issuedBy", fine.IssuedBy);
        AddNullableText(cmd, "@photoEvidenceUrl", fine.PhotoEvidenceUrl);
        cmd.Parameters.Add("@evidenceUploadStatus", NpgsqlDbType.Text).Value = EvidenceUploadStatusFor(fine);
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(fine.Status);
        AddNullableTimestamp(cmd, "@publishedAt", fine.PublishedAt);
        AddNullableGuid(cmd, "@reviewedBy", fine.ReviewedBy);
        AddNullableText(cmd, "@reviewDecisionReason", fine.ReviewDecisionReason);
        AddNullableGuid(cmd, "@reversedBy", fine.ReversedBy);
        AddNullableTimestamp(cmd, "@reversedAt", fine.ReversedAt);
        AddNullableText(cmd, "@reversalReason", fine.ReversalReason);
        AddNullableTimestamp(cmd, "@appealWindowClosesAt", fine.AppealWindowClosesAt);
        AddNullableText(cmd, "@exportedPeriod", fine.ExportedPeriod);
        AddNullableGuid(cmd, "@reviewBatchId", fine.ReviewBatchId);
        AddNullableGuid(cmd, "@idempotencyKey", fine.IdempotencyKey);
        // Parametr yalnız sütun mövcud olduqda əlavə olunur — SQL-də istinad edilməyən
        // parametr saxlamaq sorğunun formasını gizli şəkildə sütundan ASILI edərdi.
        if (hasAttendanceColumn)
            AddNullableGuid(cmd, "@attendanceRecordId", fine.AttendanceRecordId);

        // D7/SEC-8: `uq_fines_manual_camera_idempotency_key` və
        // `uq_fines_one_live_auto_delay_per_leave` qismən unikal indeksləri DB tərəfində
        // QALIR (Python miqrasiyası, bu port onları YARATMIR — CLAUDE.md §7: "Miqrasiya YOX").
        // BUG FIX: əvvəl xam `PostgresException` (SqlState 23505) yuxarı sızırdı və use case
        // idempotentliyi SELECT→INSERT pəncərəsində qoruya bilmirdi. İndi indeks ADINA görə
        // budaqlanıb tipli domen istisnasına çevrilir — Python `repositories.py:1608-1644`
        // ilə eyni; naməlum indeksdə xam istisna ötürülür (fail-loud).
        int affected;
        try
        {
            affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == UniqueViolationSqlState)
        {
            throw TranslateUniqueViolation(ex, fine);
        }

        AssertWriteApplied(affected, fine, _log);
    }

    /// <summary>
    /// K-04 — yazının FAKTİKİ tətbiq olunduğunu təsdiqləyir.
    /// <para>
    /// Keçid matrisi qapısı (<see cref="SaveConflictGate"/>) yazını rədd etdikdə sətrin
    /// DB-dəki vəziyyəti aqreqatın yükləndiyi vəziyyət DEYİL. <c>ExecuteNonQuery</c> bu halda
    /// istisna atmır, <c>0</c> qaytarır — nəticəni yoxlamasaydıq başqa nəzarətçinin qərarı
    /// sükutla əzilərdi.
    /// </para>
    /// </summary>
    /// <remarks><c>internal static</c>: canlı DB olmadan sınana bilsin
    /// (<c>AuditCriticalWriteConflictExceptionTests</c>).</remarks>
    internal static void AssertWriteApplied(
        int affected, Fine fine, ILogger<SupabaseFineRepository>? log = null)
    {
        if (affected != 0) return;

        log?.LogCritical(
            "FINE_WRITE_CONFLICT — cərimənin DB vəziyyəti gözlənilən keçidə uyğun gəlmir; " +
            "yazı tətbiq edilmədi. id={FineId} tenant={TenantId} employee={EmployeeId} " +
            "attemptedStatus={AttemptedStatus} exportedPeriod={ExportedPeriod} reviewedBy={ReviewedBy}",
            fine.Id, fine.TenantId, fine.EmployeeId,
            StatusToDb(fine.Status), fine.ExportedPeriod, fine.ReviewedBy);

        throw new AuditCriticalWriteConflictException(
            "kompasos.fines", fine.Id,
            $"Cərimə üzərində artıq qərar verilib — '{StatusToDb(fine.Status)}' yazısı tətbiq " +
            "edilmədi (başqa nəzarətçi eyni cəriməni nəşr etdi, sildi və ya ləğv etdi). " +
            "Siyahını yeniləyib qərarı təkrar verin.");
    }

    /// <summary>Postgres `unique_violation` — `IFineRepository.SaveAsync` müqaviləsi.</summary>
    private const string UniqueViolationSqlState = "23505";

    /// <summary>
    /// Unikal indeks pozuntusunu tipli domen istisnasına çevirir. İki indeks EYNİ istisnaya
    /// yığılsaydı YANLIŞ diaqnoz qoyulardı: biri idempotentlik (tut, mövcudu qaytar), digəri
    /// yarış qapağıdır (tutma, Saga kompensasiya etsin).
    /// </summary>
    private static Exception TranslateUniqueViolation(PostgresException ex, Fine fine) => ex.ConstraintName switch
    {
        "uq_fines_manual_camera_idempotency_key" => new DuplicateFineSubmissionException(
            "Eyni idempotentlik açarı ilə cərimə artıq mövcuddur (DB unikal indeksi).",
            fine.Id, fine.IdempotencyKey, ex),

        "uq_fines_one_live_auto_delay_per_leave" => new ConcurrentVerificationConflictException(
            "Bu icazə üçün cərimə artıq başqa təsdiq tərəfindən yaradılıb (DB unikal indeksi).",
            fine.Id, fine.LeaveRequestId, ex),

        // migration 001 — işə gecikmə üçün eyni semantika: idempotentlik DEYİL, YARIŞ qapağı.
        // Saga onu tutmur, kompensasiya işə düşür (ikiqat pul kəsintisi sükutla keçməsin).
        "uq_fines_one_live_auto_late_arrival_per_attendance" => new ConcurrentVerificationConflictException(
            "Bu davamiyyət qeydi üçün cərimə artıq başqa təsdiq tərəfindən yaradılıb (DB unikal indeksi).",
            fine.Id, fine.AttendanceRecordId, ex),

        // Naməlum indeks — xam istisna saxlanılır, uydurma izah verilmir.
        _ => ex,
    };

    /// <remarks><c>internal</c> (əvvəl <c>private</c>): <see cref="SupabaseMonthlyReportFactsProvider"/>
    /// bu mapping-i YENİDƏN İSTİFADƏ edir — bax <see cref="SelectColumnsFor"/>. Sütun sırası
    /// ordinal indekslərlə bağlıdır, ona görə ikisi HƏMİŞƏ birlikdə istifadə olunmalıdır.
    /// <para>
    /// <b>23-cü ordinal miqrasiyadan asılı DEYİL:</b> <c>attendance_record_id</c> sütunu
    /// olmayan bazada <see cref="SelectColumnsFor"/> onun yerinə <c>NULL::uuid</c> seçir, yəni
    /// sütun sayı və sırası hər iki halda eynidir — bu metod dəyişmir.
    /// </para></remarks>
    internal static Fine ReadFine(NpgsqlDataReader r)
    {
        var fineTypeId = r.IsDBNull(5) ? (Guid?)null : r.GetGuid(5);
        var leaveRequestId = r.IsDBNull(6) ? (Guid?)null : r.GetGuid(6);
        var issuedBy = r.IsDBNull(8) ? (Guid?)null : r.GetGuid(8);
        var photoEvidenceUrl = r.IsDBNull(9) ? null : r.GetString(9);
        var publishedAt = r.IsDBNull(11) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(11);
        var reviewedBy = r.IsDBNull(12) ? (Guid?)null : r.GetGuid(12);
        var reviewDecisionReason = r.IsDBNull(13) ? null : r.GetString(13);
        var reversedBy = r.IsDBNull(14) ? (Guid?)null : r.GetGuid(14);
        var reversedAt = r.IsDBNull(15) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(15);
        var reversalReason = r.IsDBNull(16) ? null : r.GetString(16);
        var appealWindowClosesAt = r.IsDBNull(17) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(17);
        var exportedPeriod = r.IsDBNull(18) ? null : r.GetString(18);
        var reviewBatchId = r.IsDBNull(19) ? (Guid?)null : r.GetGuid(19);
        var idempotencyKey = r.IsDBNull(20) ? (Guid?)null : r.GetGuid(20);

        return Fine.Reconstitute(
            id: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            employeeId: r.GetGuid(2),
            storeId: r.GetGuid(3),
            source: SourceFromDb(r.GetString(4)),
            amount: new Money(r.GetDecimal(7)),
            // `created_at` domen `IssuedAt`-in mənbəyidir — Python `_SELECT`-in
            // `created_at AS issued_at` sütunu ilə EYNİ qərar (`fine_date` yalnız
            // aylıq süzgəc üçündür, domen sahəsi deyil).
            issuedAt: r.GetFieldValue<DateTimeOffset>(21),
            fineTypeId: fineTypeId,
            leaveRequestId: leaveRequestId,
            issuedBy: issuedBy,
            photoEvidenceUrl: photoEvidenceUrl,
            idempotencyKey: idempotencyKey,
            status: StatusFromDb(r.GetString(10)),
            publishedAt: publishedAt,
            reviewedBy: reviewedBy,
            reviewDecisionReason: reviewDecisionReason,
            appealWindowClosesAt: appealWindowClosesAt,
            reversedBy: reversedBy,
            reversedAt: reversedAt,
            reversalReason: reversalReason,
            exportedPeriod: exportedPeriod,
            reviewBatchId: reviewBatchId,
            hasOpenAppeal: r.GetBoolean(22),
            attendanceRecordId: r.IsDBNull(23) ? (Guid?)null : r.GetGuid(23));
    }

    private static void AddNullableGuid(NpgsqlCommand cmd, string name, Guid? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.Uuid).Value = (object?)value ?? DBNull.Value;

    private static void AddNullableText(NpgsqlCommand cmd, string name, string? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.Text).Value = (object?)value ?? DBNull.Value;

    private static void AddNullableTimestamp(NpgsqlCommand cmd, string name, DateTimeOffset? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.TimestampTz).Value = (object?)value ?? DBNull.Value;

    private static string SourceToDb(FineSource s) => s switch
    {
        FineSource.AutoDelay => "AUTO_DELAY",
        FineSource.ManualCamera => "MANUAL_CAMERA",
        // migration 001 tətbiq olunmayıbsa Postgres burada `invalid input value for enum`
        // atır — sükutla AUTO_DELAY-ə düşmək YANLIŞ mənbə ilə pul kəsmək olardı.
        FineSource.AutoLateArrival => "AUTO_LATE_ARRIVAL",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum cərimə mənbəyi."),
    };

    private static FineSource SourceFromDb(string s) => s switch
    {
        "AUTO_DELAY" => FineSource.AutoDelay,
        "MANUAL_CAMERA" => FineSource.ManualCamera,
        "AUTO_LATE_ARRIVAL" => FineSource.AutoLateArrival,
        _ => throw new NotSupportedException($"Naməlum cərimə mənbəyi DB-dən gəldi: {s}"),
    };

    // Köhnə `ACTIVE` dəyəri BURADA QƏSDƏN YOXDUR (miqrasiya 003 mövcud sətirləri
    // `ACTIVE` → `PUBLISHED` çevirib) — bax `FineStatus` enum şərhi.
    private static string StatusToDb(FineStatus s) => s switch
    {
        FineStatus.PendingReview => "PENDING_REVIEW",
        FineStatus.Published => "PUBLISHED",
        FineStatus.Reversed => "REVERSED",
        FineStatus.Reduced => "REDUCED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum cərimə statusu."),
    };

    private static FineStatus StatusFromDb(string s) => s switch
    {
        "PENDING_REVIEW" => FineStatus.PendingReview,
        "PUBLISHED" => FineStatus.Published,
        "REVERSED" => FineStatus.Reversed,
        "REDUCED" => FineStatus.Reduced,
        _ => throw new NotSupportedException($"Naməlum cərimə statusu DB-dən gəldi: {s}"),
    };
}
