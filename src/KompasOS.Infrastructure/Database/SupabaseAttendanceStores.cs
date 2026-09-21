using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

// Bu fayl `kompasos.attendance_records` üzərində İKİ portu saxlayır: yazma
// (`IAttendanceStore`, Morning Check-in axını) və toplu oxu (`IAttendanceQueryStore`,
// aylıq davamiyyət hesabatı). Eyni cədvəl, eyni sütun adları — ayrı fayllara bölmək
// "hansı sütun hansı statusda dolur?" qərarını iki başlıqda saxlayardı.
//
// ─────────────────────────────────────────────────────────────────────────────
// TENANT SCOPE BOŞLUĞU — AÇIQ ETİRAF
// ─────────────────────────────────────────────────────────────────────────────
// `IAttendanceStore`/`IAttendanceQueryStore` imzalarında tenant parametri YOXDUR
// (Batch B refactor-u hələ bu portlara çatmayıb). Ona görə bu adapterlər sessiyanı
// `TenantScope.Root` ilə açır. Bu, "tenant izolyasiyası yoxdur" demək DEYİL:
//   * yazma yolunda tenant sətrin ÖZÜNDƏN gəlir (`employees` JOIN-i ilə) — yəni səhv
//     tenant-a sətir yazmaq mümkün deyil;
//   * Verify/Reject sətri təsadüfi UUID PK ilə ünvanlayır (təxminlə tapılmır);
//   * çağıran UC-lər `StoreScope.Assert` ilə mağaza sərhədini onsuz da yoxlayır.
// Buna baxmayaraq bu, sxem deyil İNTERFEYS qüsurudur və hesabatda qeyd olunub —
// port `TenantScope` qəbul edən kimi buradakı `Root` sətirlərini dəyişmək kifayətdir.

/// <summary>
/// SPEC — Morning Check-in yazma yolu (<see cref="IAttendanceStore"/>) →
/// <c>kompasos.attendance_records</c>.
/// <para>
/// <b><c>work_date</c> MAĞAZANIN YERLİ TARİXİDİR, UTC-nin deyil:</b>
/// <c>(@at AT TIME ZONE s.timezone)::date</c> ilə DB-də hesablanır. C# tərəfdə
/// <c>serverTime.UtcDateTime.Date</c> yazsaydıq, UTC+4 mağazasında saat 02:00-da gələn işçi
/// ƏVVƏLKİ günün sətrinə düşərdi və <c>(employee_id, work_date)</c> unikallığı səhv günü
/// bağlayardı.
/// </para>
/// </summary>
public sealed class SupabaseAttendanceStore : TenantScopedRepositoryBase, IAttendanceStore
{
    /// <summary>DB <c>chk_attendance_rejected</c> ilə eyni minimum — Postgres CHECK
    /// pozuntusunu xam <c>PostgresException</c> kimi yuxarı buraxmaq əvəzinə burada
    /// oxunaqlı domen mesajı veririk.</summary>
    private const int MinRejectReasonLength = 10;

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseAttendanceStore> _log;

    public SupabaseAttendanceStore(IConfigManager config, ILogger<SupabaseAttendanceStore> log)
    {
        _config = config;
        _log = log;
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

    /// <summary>
    /// <c>INSERT … SELECT FROM employees JOIN stores</c> — tenant və mağaza sətrin özündən
    /// gəlir, çünki port yalnız <paramref name="employeeId"/> ötürür. İşçi yoxdursa və ya
    /// mağazaya bağlı deyilsə HEÇ NƏ yazılmır: <c>RETURNING</c> boş qalır və açıq istisna atılır
    /// (mağazasız işçi üçün <c>store_id NOT NULL</c> sütununu uydurmaq olmaz).
    /// </summary>
    public async Task<Guid> CreatePendingAsync(
        Guid employeeId, DateTimeOffset serverTime, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — davamiyyət sətri yazıla bilmədi " +
                "(attendance AUDİT-KRİTİKdir, sükutla atlanmır).");

        await using var session = await src.OpenScopedAsync(TenantScope.Root, cancellationToken).ConfigureAwait(false);
        // ⚠️ ON CONFLICT-in `WHERE` şərti MƏCBURİDİR.
        //
        // Əvvəl `DO UPDATE` şərtsiz idi: günün sətri hansı vəziyyətdə olursa-olsun
        // `PENDING_VERIFICATION`-a QAYTARILIRDI. Bu qüsur indiyə qədər görünməmişdi, çünki
        // metodun istehsalatda çağıranı YOX idi. Kiosk girişinə bağlandığı andan isə real
        // olurdu: işçi nahardan sonra terminala təkrar daxil olanda operatorun ARTIQ
        // təsdiqlədiyi (və cəriməsi hesablanmış) sətir yenidən «gözləyir»ə düşərdi —
        // operator eyni günü iki dəfə təsdiqləyər, `is_late`/`late_minutes` isə ikinci
        // girişin saatına görə YENİDƏN hesablanardı.
        //
        // İndi yalnız hələ QƏRAR ALMAMIŞ (`NOT_STARTED`/`PENDING_VERIFICATION`) və ya rədd
        // edilmiş sətir yenilənir. `VERIFIED` sətir TOXUNULMUR — gün ərzində təkrar giriş
        // davamiyyət qərarını dəyişmir.
        //
        // `WHERE` uyğun gəlməyəndə `RETURNING` BOŞ qalır, ona görə aşağıdakı `SELECT`
        // fallback-i mövcud sətrin id-sini qaytarır: metodun müqaviləsi «günün sətrinin
        // id-si» verməkdir, «yeni sətir yaratmaq» yox.
        // ── İŞ GÜNÜ (`work_date`) TƏQVİM GÜNÜ DEYİL ────────────────────────────
        //
        // <b>Nə sınmışdı:</b> `work_date` sadəcə `(@at AT TIME ZONE s.timezone)::date` idi.
        // Gecə növbəsində (22:00–06:00) işləyən işçi üçün bu, növbəni İKİ GÜNƏ bölürdü:
        // 22:10-da gələn D gününə, 00:10-da gələn isə D+1-ə düşürdü. İki nəticəsi var idi:
        //   1) `VerifyAsync` planlanmış başlanğıcı `a.work_date` üzərindən axtarır — səhv
        //      gün seçiləndə gecikmə səhv ölçülürdü;
        //   2) `(employee_id, work_date)` unikaldır: NÖVBƏTİ gecənin check-in-i əvvəlki
        //      günün `VERIFIED` sətri ilə toqquşub `WHERE … <> 'VERIFIED'` səbəbindən
        //      SÜKUTLA udulurdu — işçi gəlir, sistem onu görmür.
        //
        // Qayda `VerifyAsync`-dəki namizəd seçimi ilə EYNİ meyardadır: gecə növbəsi
        // `end_time <= start_time` ilə tanınır (bayrağa deyil, saatların ÖZÜNƏ söykənir) və
        // `[start, end)` yarı-açıq pəncərəsi gəliş anını əhatə edirsə iş günü ƏVVƏLKİ gündür.
        // İki yerdə fərqli qayda saxlasaq, biri dəyişəndə digəri sükutla köhnələrdi.
        await using var cmd = new NpgsqlCommand(@"
            WITH ctx AS (
                SELECT e.id AS emp, e.tenant_id, e.store_id, s.timezone,
                       (@at AT TIME ZONE s.timezone)::date AS local_date
                  FROM kompasos.employees e
                  JOIN kompasos.stores    s ON s.id = e.store_id
                 WHERE e.id = @e
            ),
            wd AS (
                SELECT ctx.emp, ctx.tenant_id, ctx.store_id,
                       COALESCE((
                           SELECT ctx.local_date - 1
                             FROM kompasos.shift_assignments sa
                             JOIN kompasos.work_modes wm ON wm.id = sa.work_mode_id
                            WHERE sa.employee_id = ctx.emp
                              AND sa.is_off_day  = FALSE
                              AND sa.shift_date  = ctx.local_date - 1
                              AND wm.end_time   <= wm.start_time
                              AND @at >= ((sa.shift_date + wm.start_time) AT TIME ZONE ctx.timezone)
                              -- DIQQET: interval TEK apostrofla yazilir.
                              -- Burada qosa apostrof vardi. C# verbatim setrinde qosa
                              -- apostrof iki AYRICA apostrofdur, PL/pgSQL-deki kimi
                              -- qacirilmis tek apostrof DEYIL - Postgres onu bos setir +
                              -- metn kimi oxuyur ve 42601 sintaksis xetasi verir.
                              -- Netice: SEHER CHECK-IN HEC VAXT ISLEMIRDI, yeni
                              -- attendance_records setri yaradilmirdi ve ondan asili her
                              -- sey (tabel, gecikme cerimesi, qayidis tesdiqi) girissiz
                              -- qalirdi. Izah SqlVerbatimQuotingTests-dedir.
                              AND @at <  ((sa.shift_date + wm.start_time
                                           + interval '1 day'
                                           + (wm.end_time - wm.start_time)) AT TIME ZONE ctx.timezone)
                            LIMIT 1
                       ), ctx.local_date) AS work_date
                  FROM ctx
            ),
            upserted AS (
                INSERT INTO kompasos.attendance_records
                    (id, tenant_id, employee_id, store_id, work_date,
                     check_in_status, requested_at, updated_at)
                SELECT gen_random_uuid(), wd.tenant_id, wd.emp, wd.store_id, wd.work_date,
                       'PENDING_VERIFICATION'::kompasos.check_in_status, @at, now()
                  FROM wd
                ON CONFLICT (employee_id, work_date) DO UPDATE SET
                    check_in_status = 'PENDING_VERIFICATION'::kompasos.check_in_status,
                    requested_at    = EXCLUDED.requested_at,
                    reject_reason   = NULL,
                    rejected_at     = NULL,
                    updated_at      = now()
                WHERE kompasos.attendance_records.check_in_status
                      <> 'VERIFIED'::kompasos.check_in_status
                RETURNING id
            )
            SELECT id FROM upserted
            UNION ALL
            SELECT a.id
              FROM kompasos.attendance_records a, wd
             WHERE a.employee_id = wd.emp
               AND a.work_date   = wd.work_date
            LIMIT 1", session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = serverTime;

        var id = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (id is not Guid recordId)
            throw new InvalidOperationException(
                $"İşçi {employeeId} tapılmadı və ya mağazaya bağlı deyil — davamiyyət sətri açıla bilmədi.");

        return recordId;
    }

    /// <summary>
    /// <inheritdoc cref="IAttendanceStore.ListPendingAsync"/>
    /// <para>
    /// Sıralama <c>requested_at ASC</c>-dir: ən çox gözləyən işçi başda olur. Yenidən
    /// sıralama (məs. gecikməyə görə) operator üçün ƏDALƏTSİZ olardı — kim tez gəlibsə
    /// növbəsi də tez çatmalıdır.
    /// </para>
    /// <para>
    /// <c>LIMIT</c> həmişə tətbiq olunur: limitsiz sorğu böyük şəbəkədə operator ekranını
    /// dondurardı və növbənin ilk 50 sətrindən sonrası onsuz da bir ekrana sığmır.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<PendingCheckIn>> ListPendingAsync(
        Guid tenantId, Guid? storeId, int limit, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return Array.Empty<PendingCheckIn>();

        var scope = TenantScope.FromTenantId(tenantId);
        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT a.id, a.tenant_id, a.employee_id, a.store_id,
                   COALESCE(
                       NULLIF(TRIM(COALESCE(e.first_name, '') || ' ' || COALESCE(e.last_name, '')), ''),
                       e.username, e.id::text) AS full_name,
                   p.name_az,
                   a.requested_at
              FROM kompasos.attendance_records a
              JOIN kompasos.employees e ON e.id = a.employee_id
              LEFT JOIN kompasos.positions p ON p.id = e.position_id
             WHERE a.tenant_id = @t
               AND a.check_in_status = 'PENDING_VERIFICATION'::kompasos.check_in_status
               AND (@s::uuid IS NULL OR a.store_id = @s)
             ORDER BY a.requested_at ASC
             LIMIT @lim", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@s", NpgsqlDbType.Uuid).Value = storeId is Guid sid ? sid : (object)DBNull.Value;
        cmd.Parameters.Add("@lim", NpgsqlDbType.Integer).Value = limit <= 0 ? 50 : Math.Min(limit, 500);

        var list = new List<PendingCheckIn>();
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new PendingCheckIn(
                AttendanceId: r.GetGuid(0),
                TenantId: r.GetGuid(1),
                EmployeeId: r.GetGuid(2),
                StoreId: r.GetGuid(3),
                EmployeeName: r.IsDBNull(4) ? "—" : r.GetString(4),
                PositionName: r.IsDBNull(5) ? null : r.GetString(5),
                RequestedAtUtc: r.GetFieldValue<DateTimeOffset>(6).ToUniversalTime()));
        }
        return list;
    }

    /// <summary>
    /// <c>WHERE … AND check_in_status = 'PENDING_VERIFICATION'</c> şərti idempotentliyi verir:
    /// iki operator eyni sətri paralel təsdiqləsə ikincisi 0 sətir toxunur və
    /// <see cref="AttendanceVerifyResult.NotApplied"/> alır — yəni <c>verified_by</c>
    /// birincinin üzərinə sükutla yazılmır.
    /// <para>
    /// <b><c>RETURNING</c> niyə:</b> işə gecikmə cəriməsi <c>is_late</c>/<c>late_minutes</c>
    /// dəyərlərindən hesablanır. Onları ayrıca <c>SELECT</c> ilə oxusaydıq UPDATE ilə SELECT
    /// arasında yarış pəncərəsi açılardı (sətir bu aralıqda dəyişə/silinə bilər) — pul kəsintisinin
    /// bazası EYNİ atomik əməliyyatdan gəlməlidir.
    /// </para>
    /// </summary>
    public async Task<AttendanceVerifyResult> VerifyAsync(
        Guid attendanceId, Guid verifiedByOperatorId, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — davamiyyət təsdiqi yazıla bilmədi.");

        await using var session = await src.OpenScopedAsync(TenantScope.Root, cancellationToken).ConfigureAwait(false);
        // ─────────────────────────────────────────────────────────────────────────
        // GECİKMƏ BURADA HESABLANIR VƏ YAZILIR.
        //
        // ƏVVƏL: `SET` yalnız statusu dəyişirdi, `RETURNING` isə `COALESCE(is_late,false)`
        // OXUYURDU. Həmin sütunları YAZAN heç nə yox idi — nə bu adapter (`CreatePendingAsync`
        // INSERT siyahısında da yoxdurlar), nə DB trigger-i (sütun sadəcə `DEFAULT FALSE`).
        // Nəticə: `RETURNING` HƏMİŞƏ `false, 0` qaytarırdı və
        // `AttendanceApprovalUseCase.IssueLateArrivalFineAsync` ilk sətrindən
        // (`if (!verified.IsLate || verified.LateMinutes <= 0) return null;`) çıxırdı.
        // Yəni işə gecikmə cəriməsi — Root parametrləri, `LatenessFinePolicy`,
        // `FineSource.AutoLateArrival` və `001-late-arrival-fine.sql` miqrasiyası daxil
        // olmaqla BÜTÜN zəncir — heç vaxt işə düşə bilmirdi.
        //
        // ⚠️ BAZA ANI `requested_at`-dır, `now()` DEYİL — ANTİ-FRAUD QAYDASI (M-3).
        //
        // İlk yazılışda burada `now()` işlədilmişdi və bu, PUL XƏTASI idi: `now()` operatorun
        // TƏSDİQ anıdır. Növbədə 3 saat gözləyən sətir təsdiqlənəndə 5 dəqiqə gecikən işçi
        // 3 saat 5 dəqiqəyə görə cərimələnərdi — yəni işçi OPERATORUN yavaşlığına görə pul
        // itirərdi. Layihənin öz qaydası bunu açıq qadağan edir: «cərimə operatorun KLİK
        // anına görə deyil, təsdiqlənmiş FAKTİKİ vaxta görə hesablanır»
        // (`LeaveVerificationQueueViewModel` başlığı, M-3).
        //
        // `requested_at` işçinin kioskda PIN daxil etdiyi andır və server saatı ilə yazılır
        // (`CreatePendingAsync` → `@at`), yəni terminalın lokal saatından asılı deyil.
        // Operator TƏSDİQLƏYİR ki, gələn həqiqətən həmin işçidir — gəliş ANINI dəyişmir.
        //
        // PLANLANMIŞ BAŞLANĞIC: `shift_assignments` (işçi + gün) → `work_modes.start_time`.
        // Mağazanın `timezone`-u ilə birləşdirilir, çünki `start_time` saat qurşağı
        // daşımayan `time`-dır: UTC kimi oxusaydıq gecikmə saat qurşağı qədər sürüşərdi.
        //
        // GECƏ NÖVBƏSİ (`is_overnight`): 22:00-da başlayan növbəyə 00:10-da gələn işçinin
        // `work_date`-i ARTIQ NÖVBƏTİ GÜNDÜR, növbənin `shift_date`-i isə əvvəlki gün.
        // Sadə `sa.shift_date = a.work_date` şərti belə halda HEÇ NƏ tapmır və 2 saat
        // gecikmiş işçi cəriməsiz qalırdı. Ona görə əvvəlki günün gecə növbəsi də namizəddir.
        //
        // ⚠️ NAMİZƏD SEÇİMİ «BAŞLAYIB-BAŞLAMAMAĞA» GÖRƏ APARILA BİLMƏZ.
        // İlk yazılışda seçim «gəlişdən ƏVVƏL başlayan ƏN SONUNCU» idi və bu, öz növbəsində
        // pul xətası yaradırdı: gecə növbəsində işləyən, D-1 və D günləri üçün eyni növbəsi
        // olan işçi D günü 21:50-də — yəni 10 dəqiqə ERKƏN — gələndə D 22:00 hələ
        // başlamadığı üçün namizədlikdən düşür, D-1 22:00 (səhər 06:00-da BİTMİŞ növbə) isə
        // «başlayıb» sayılıb seçilirdi → 1415 dəqiqə «gecikmə» → erkən gələn işçiyə cərimə.
        //
        // Düzgün meyar növbənin PƏNCƏRƏSİDİR: `[start, end)` yarı-açıq aralığı gəliş anını
        // əhatə edirsə həmin növbədir; əhatə edən yoxdursa (erkən/gec gəliş) başlanğıcı ƏN
        // YAXIN olan seçilir. Yarı-açıqlıq domendəki `TimeRange.Covers` ilə eyni qaydadır.
        // `end_time <= start_time` gecə növbəsini bildirir (24 saatlıq rejimdə bərabərlik
        // tam sutka verir) — `is_overnight` bayrağı ilə üst-üstə düşür, lakin hesablama
        // bayrağa deyil, saatların ÖZÜNƏ söykənir.
        //
        // TOLERANTLIQ Root parametridir (`LATE_TOLERANCE_MINUTES`, defolt 15) və EYNİ
        // sorğuda oxunur — çağıran qat onu ayrıca oxusaydı, oxu ilə UPDATE arasında Root
        // dəyəri dəyişə bilərdi və cərimə iki fərqli qaydaya görə hesablanardı.
        //
        // NÖVBƏ TƏYİN EDİLMƏYİBSƏ gecikmə YOXDUR (`is_late=false`): planlanmış başlanğıc
        // olmadan «gecikmə» ölçüsüz anlayışdır və şübhə işçinin xeyrinə həll olunur
        // (`AttendanceRecord.AssessLateness` də `scheduledStart is null` üçün eyni qərarı verir).
        // ─────────────────────────────────────────────────────────────────────────
        await using var cmd = new NpgsqlCommand(@"
            WITH tolerance AS (
                SELECT COALESCE(MAX(NULLIF(sl.limit_value, '')::int), 15) AS minutes
                  FROM kompasos.attendance_records a
                  LEFT JOIN kompasos.system_limits sl
                         ON sl.tenant_id = a.tenant_id
                        AND sl.limit_key = 'LATE_TOLERANCE_MINUTES'
                 WHERE a.id = @id
            ),
            planned AS (
                SELECT a.id, a.requested_at, sel.scheduled_start
                  FROM kompasos.attendance_records a
                  JOIN kompasos.stores s ON s.id = a.store_id
                  LEFT JOIN LATERAL (
                      SELECT c.scheduled_start
                        FROM (
                            SELECT ((sa.shift_date + wm.start_time) AT TIME ZONE s.timezone)
                                       AS scheduled_start,
                                   ((sa.shift_date + wm.start_time
                                     + CASE WHEN wm.end_time <= wm.start_time
                                            THEN interval '1 day' ELSE interval '0' END
                                     + (wm.end_time - wm.start_time)) AT TIME ZONE s.timezone)
                                       AS scheduled_end
                              FROM kompasos.shift_assignments sa
                              JOIN kompasos.work_modes wm ON wm.id = sa.work_mode_id
                             WHERE sa.employee_id = a.employee_id
                               AND sa.is_off_day  = FALSE
                               AND (sa.shift_date = a.work_date
                                    OR (wm.is_overnight AND sa.shift_date = a.work_date - 1))
                        ) c
                       ORDER BY
                             -- 1) gəliş anı növbənin İÇİNDƏDİRSƏ (yarı-açıq [start, end)) o növbədir
                             (a.requested_at >= c.scheduled_start
                              AND a.requested_at <  c.scheduled_end) DESC,
                             -- 2) əhatə edən yoxdursa başlanğıcı ƏN YAXIN olan
                             abs(EXTRACT(EPOCH FROM (a.requested_at - c.scheduled_start))) ASC
                       LIMIT 1
                  ) sel ON TRUE
                 WHERE a.id = @id
            )
            UPDATE kompasos.attendance_records
               SET check_in_status = 'VERIFIED'::kompasos.check_in_status,
                   verified_at     = now(),
                   verified_by     = @op,
                   updated_at      = now(),
                   late_minutes    = GREATEST(0, FLOOR(
                                         EXTRACT(EPOCH FROM (p.requested_at - p.scheduled_start)) / 60.0
                                     )::int - t.minutes),
                   is_late         = (GREATEST(0, FLOOR(
                                         EXTRACT(EPOCH FROM (p.requested_at - p.scheduled_start)) / 60.0
                                     )::int - t.minutes) > 0)
              FROM planned p, tolerance t
             WHERE kompasos.attendance_records.id = @id
               AND p.id = @id
               AND kompasos.attendance_records.check_in_status
                   = 'PENDING_VERIFICATION'::kompasos.check_in_status
            -- Açıq cast: sütunun DB tipi (smallint/integer/bool) nə olursa olsun oxuma
            -- tərəfdə tip uyğunsuzluğu ilə çökməsin.
            --
            -- NÖVBƏ TƏYİN EDİLMƏYƏNDƏ nə baş verir (canlı bazada ölçüldü): `scheduled_start`
            -- NULL olur, çıxma və `FLOOR(...)::int` NULL verir, LAKİN PostgreSQL-in
            -- `GREATEST`-i NULL arqumentləri NƏZƏRƏ ALMIR (əksər digər DB-lərdən fərqli) —
            -- yəni `GREATEST(0, NULL)` = 0. Nəticə: `late_minutes = 0`, `is_late = false`.
            -- Bu, ARZU OLUNAN davranışdır (gecikmə məlum deyilsə cərimə yaranmır, şübhə
            -- işçinin xeyrinədir), lakin mexanizm NULL-ın yayılması DEYİL — gələcək oxucu
            -- «NULL keçir» fərziyyəsi ilə burada dəyişiklik etməsin.
            RETURNING kompasos.attendance_records.tenant_id,
                      kompasos.attendance_records.employee_id,
                      kompasos.attendance_records.store_id,
                      COALESCE(kompasos.attendance_records.is_late, false)::boolean,
                      COALESCE(kompasos.attendance_records.late_minutes, 0)::int",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = attendanceId;
        cmd.Parameters.Add("@op", NpgsqlDbType.Uuid).Value = verifiedByOperatorId;

        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            _log.LogWarning("ATTENDANCE_VERIFY_NOOP id={Id} — sətir yoxdur və ya artıq qərar alıb.", attendanceId);
            return AttendanceVerifyResult.NotApplied;
        }

        return new AttendanceVerifyResult(
            Ok: true,
            TenantId: r.GetGuid(0),
            EmployeeId: r.GetGuid(1),
            StoreId: r.GetGuid(2),
            IsLate: r.GetBoolean(3),
            LateMinutes: r.GetInt32(4));
    }

    /// <summary>
    /// SAGA kompensasiyası — <c>VERIFIED → PENDING_VERIFICATION</c>.
    /// <para>
    /// <c>AND verified_by = @op</c> şərti: yalnız TƏSDİQİ EDƏN operatorun sətri geri qaytarılır.
    /// Bu şərt olmasaydı, paralel ikinci operatorun uğurlu təsdiqi birinci operatorun uğursuz
    /// cərimə addımına görə ləğv olunardı.
    /// </para>
    /// <para>
    /// <c>verified_at</c>/<c>verified_by</c> NULL-a qaytarılır ki, sətir «heç vaxt təsdiqlənməmiş»
    /// vəziyyətinə tam qayıtsın — qalıq <c>verified_by</c> hesabatda saxta təsdiq göstərərdi.
    /// </para>
    /// </summary>
    public async Task<bool> RevertVerificationAsync(
        Guid attendanceId, Guid verifiedByOperatorId, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — davamiyyət təsdiqi geri qaytarıla bilmədi.");

        await using var session = await src.OpenScopedAsync(TenantScope.Root, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.attendance_records
               SET check_in_status = 'PENDING_VERIFICATION'::kompasos.check_in_status,
                   verified_at     = NULL,
                   verified_by     = NULL,
                   updated_at      = now()
             WHERE id = @id
               AND check_in_status = 'VERIFIED'::kompasos.check_in_status
               AND verified_by = @op",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = attendanceId;
        cmd.Parameters.Add("@op", NpgsqlDbType.Uuid).Value = verifiedByOperatorId;

        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (affected == 0)
            _log.LogWarning(
                "ATTENDANCE_COMPENSATION_NOOP id={Id} op={Op} — sətir bu operator tərəfindən " +
                "təsdiqlənmiş halda tapılmadı; ƏL İLƏ uzlaşdırma tələb oluna bilər.",
                attendanceId, verifiedByOperatorId);
        return affected > 0;
    }

    /// <inheritdoc cref="VerifyAsync"/>
    public async Task<bool> RejectAsync(
        Guid attendanceId, Guid rejectedByOperatorId, string reason, CancellationToken cancellationToken = default)
    {
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinRejectReasonLength)
            throw new ArgumentException(
                $"Rədd səbəbi minimum {MinRejectReasonLength} simvol olmalıdır (DB chk_attendance_rejected).",
                nameof(reason));

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — davamiyyət rəddi yazıla bilmədi.");

        await using var session = await src.OpenScopedAsync(TenantScope.Root, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.attendance_records
               SET check_in_status = 'REJECTED'::kompasos.check_in_status,
                   reject_reason   = @reason,
                   rejected_at     = now(),
                   verified_by     = @op,
                   updated_at      = now()
             WHERE id = @id
               AND check_in_status = 'PENDING_VERIFICATION'::kompasos.check_in_status",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = attendanceId;
        cmd.Parameters.Add("@op", NpgsqlDbType.Uuid).Value = rejectedByOperatorId;
        cmd.Parameters.Add("@reason", NpgsqlDbType.Text).Value = cleaned;

        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (affected == 0)
            _log.LogWarning("ATTENDANCE_REJECT_NOOP id={Id} — sətir yoxdur və ya artıq qərar alıb.", attendanceId);
        return affected > 0;
    }
}

/// <summary>
/// Aylıq davamiyyət hesabatı (<see cref="IAttendanceQueryStore"/>) →
/// <c>kompasos.attendance_records</c> + <c>employees</c> + <c>stores</c>.
/// <para>
/// <b><see cref="AttendanceRow.CheckOut"/> HƏMİŞƏ <c>null</c>-dur:</b> canlı sxemada
/// <c>attendance_records</c> yalnız GÜNÜN BAŞLANĞICINI saxlayır (<c>requested_at</c> /
/// <c>verified_at</c>) — «çıxış vaxtı» sütunu YOXDUR. Bunu <c>verified_at</c> ilə doldurmaq
/// hesabatda saxta çıxış saatı göstərərdi, ona görə sahə bilərəkdən boş qalır (bax hesabat).
/// </para>
/// <para>
/// <b>Saatlar mağazanın YERLİ zonasındadır:</b> <c>AT TIME ZONE s.timezone</c> DB-də tətbiq
/// olunur — <see cref="TimeOnly"/> zona daşımadığı üçün çevrilmə C#-a qalsaydı hesabat
/// serverin zonasına görə sürüşərdi.
/// </para>
/// </summary>
public sealed class SupabaseAttendanceQueryStore : TenantScopedRepositoryBase, IAttendanceQueryStore
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseAttendanceQueryStore> _log;

    public SupabaseAttendanceQueryStore(IConfigManager config, ILogger<SupabaseAttendanceQueryStore> log)
    {
        _config = config;
        _log = log;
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

    public async Task<IReadOnlyList<AttendanceRow>> GetMonthlyAsync(
        Guid storeId, int year, int month, CancellationToken cancellationToken = default)
    {
        if (month is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(month), month, "Ay 1..12 aralığında olmalıdır.");

        var rows = new List<AttendanceRow>();
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return rows;   // oxu yolu — DSN yoxdursa boş nəticə normaldır.

        var from = new DateOnly(year, month, 1);
        var to = from.AddMonths(1);     // yarı-açıq interval: [from, to) — ayın son günü itmir.

        await using var session = await src.OpenScopedAsync(TenantScope.Root, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT ar.employee_id,
                   trim(e.first_name || ' ' || e.last_name)          AS full_name,
                   ar.work_date,
                   (ar.requested_at AT TIME ZONE s.timezone)::time   AS check_in_local,
                   ar.check_in_status::text
              FROM kompasos.attendance_records ar
              JOIN kompasos.employees e ON e.id = ar.employee_id
              JOIN kompasos.stores    s ON s.id = ar.store_id
             WHERE ar.store_id  = @store
               AND ar.work_date >= @from
               AND ar.work_date <  @to
             ORDER BY ar.work_date, e.last_name, e.first_name", session.Connection);
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = storeId;
        cmd.Parameters.Add("@from", NpgsqlDbType.Date).Value = from;
        cmd.Parameters.Add("@to", NpgsqlDbType.Date).Value = to;

        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new AttendanceRow(
                EmployeeId: r.GetGuid(0),
                EmployeeName: r.GetString(1),
                Day: r.GetFieldValue<DateOnly>(2),
                CheckIn: r.IsDBNull(3) ? null : r.GetFieldValue<TimeOnly>(3),
                CheckOut: null,   // sxemada çıxış sütunu yoxdur — bax sinif başlığı.
                Status: r.GetString(4)));
        }
        return rows;
    }
}
