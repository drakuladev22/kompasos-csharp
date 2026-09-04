using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Reports;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 6 — <see cref="IMonthlyReportFactsProvider"/> tenant DB üzərində.
/// Python <c>src/infrastructure/persistence/report_repositories.py::PostgresReportFactProvider</c>
/// köçürməsi; sütun və cədvəl adları <c>schema-snapshot.json</c>-dan yoxlanılıb, TƏXMİN
/// EDİLMƏYİB. Hər iki port EYNİ Postgres bazasını paylaşır (CLAUDE.md §7) — bu sinif
/// miqrasiya yaratmır, yalnız oxuyur.
///
/// <para>
/// <b>NİYƏ AQREQASİYA SQL-DƏDİR (yaddaşda deyil):</b> Python modul başlığının hesabı —
/// 235 işçi × 30 gün ≈ 7000 davamiyyət + 3000 satış sətri hər hesabat üçün yaddaşa
/// yüklənərdi. <c>LEFT JOIN LATERAL</c> + <c>GROUP BY</c> bunu 235 sətrə endirir və
/// hər fakt növü üçün <b>TƏK</b> sorğu qalır (N+1 yoxdur: hər işçiyə ayrıca sorğu
/// atılmır, sayğaclar lateral alt-sorğularda hesablanır).
/// </para>
///
/// <para>
/// <b>«NORMA İŞ GÜNLƏRİ» TƏRİFİ:</b> bölmə 6 sütunu adlandırır, tərifini vermir.
/// Python-dakı tərif olduğu kimi götürülür — <i>aralıqda Shift Matrix-də iş günü kimi
/// planlaşdırılmış (<c>shift_assignments.is_off_day = false</c>) günlərin sayı</i>.
/// Təqvim iş günü (5/2) alternativi rədd edilib: mağazalar 7 gün işləyir, qrafik fərdidir.
/// Planı olmayan işçi sətirdən DÜŞMÜR — norması 0 çıxır və bu, HR üçün «bu işçiyə plan
/// qurulmayıb» siqnalıdır (<c>LEFT JOIN</c>, <c>INNER JOIN</c> yox).
/// </para>
///
/// <para>
/// <b>FAKTİKİ GÜN NİYƏ <c>attendance_records</c>-DAN:</b> bölmə 6 FAYL 1 açıq yazır —
/// mənbə Morning Check-in <c>VERIFIED</c> qeydləridir, Gündəlik Tabel DEYİL. Tabel
/// menecerin təsdiqidir; tabel təsdiqlənməsə belə maaş hesablanmalıdır.
/// </para>
///
/// <para>
/// <b>ANNUAL_LEAVE_COUNTS_AS_WORKED_DAY BURADA TƏTBİQ OLUNMUR — QƏSDƏN:</b> həmin Root
/// parametri <see cref="KompasOS.Core.Domain.Attendance.AttendanceCountingPolicy"/> vasitəsilə
/// YALNIZ Gündəlik Tabelə (<c>daily_attendance_sheets</c>) tətbiq olunur; Python-un aylıq
/// hesabat sorğusunda da izi YOXDUR. Onu burada «məntiqlə» əlavə etmək eyni bazadan
/// çıxan Python və C# hesabatlarını fərqli rəqəmlərlə ayırardı. Nəticə: illik məzuniyyət
/// günü bu hesabatda faktiki iş günü sayılmır. Bu, port qüsuru deyil, iki sənədin
/// (tabel vs. aylıq hesabat) fərqli tərifidir — migration-architect-ə ayrıca bildirilib.
/// </para>
/// </summary>
public sealed class SupabaseMonthlyReportFactsProvider : TenantScopedRepositoryBase, IMonthlyReportFactsProvider
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseMonthlyReportFactsProvider> _log;

    /// <summary>Cədvəl mövcudluğu bir dəfə yoxlanılır — hər sorğuda
    /// <c>information_schema</c>-ya getmək lazımsız gecikmə yaradardı
    /// (<see cref="SupabaseFineRepository"/> ilə eyni naxış).</summary>
    private bool? _coreTablesExist;
    private bool? _notesTableExists;

    /// <summary>
    /// <c>fines.attendance_record_id</c> sütununun mövcudluğu — nümunə başına bir dəfə
    /// yoxlanılır. Sütun <c>installer/migrations/001-late-arrival-fine.sql</c> ilə gəlir və
    /// istifadəçi miqrasiyanı ÖZ vaxtında icra edir; aylıq icmal ondan ƏVVƏL də işləməlidir.
    /// <para>
    /// <c>int</c> + <see cref="Volatile"/>: <c>bool?</c> iki sahəli struct-dır və atomik
    /// yazılmır — paralel hesabat sorğularında parçalanmış oxu nəzəri olaraq mümkündür.
    /// </para>
    /// </summary>
    private int _finesAttendanceColumnProbe;   // 0 = naməlum, 1 = var, 2 = yoxdur

    private async Task<bool> HasFinesAttendanceColumnAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var cached = Volatile.Read(ref _finesAttendanceColumnProbe);
        if (cached != 0) return cached == 1;

        var exists = await SupabaseFineRepository
            .ProbeAttendanceColumnAsync(conn, ct).ConfigureAwait(false);
        Volatile.Write(ref _finesAttendanceColumnProbe, exists ? 1 : 2);
        return exists;
    }

    public SupabaseMonthlyReportFactsProvider(
        IConfigManager config, ILogger<SupabaseMonthlyReportFactsProvider> log)
    {
        _config = config;
        _log = log;
    }

    // Naxış: SupabaseFineRepository ilə EYNİ lazy-source qapısı (tək-yazıcı SemaphoreSlim,
    // ad-hoc lock yox — CLAUDE.md konkurentlik qaydası).
    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    // ─────────────── tenant qapısı ───────────────

    /// <summary>Tenant qapısı — bax <see cref="MonthlyReportScope.AssertNotRoot"/>.
    /// Base-in <see cref="TenantScopedRepositoryBase.AssertTenantScope"/> null-yoxlaması
    /// orada təkrarlanır ki, eyni qayda InMemory implementasiyaya da (base-dən törəmir)
    /// tətbiq oluna bilsin.</summary>
    private static void AssertNotRoot(TenantScope tenantScope, string operation) =>
        MonthlyReportScope.AssertNotRoot(tenantScope, operation);

    /// <summary>
    /// Hesabatın oxuduğu BÜTÜN cədvəllərin mövcudluğu TƏK sorğuda yoxlanılır.
    /// Cədvəl-cədvəl <c>EXISTS</c> sorğusu 7 ayrı gediş-gəliş olardı; nəticə
    /// tenant-dən asılı olmadığı üçün ilk çağırışdan sonra keşlənir.
    /// <para>
    /// Çatışmayan cədvəl SÜKUTLA boş nəticə vermir — açıq runtime xətası atılır
    /// (CLAUDE.md: placeholder qadağan, mənalı runtime xəta icazəli).
    /// </para>
    /// </summary>
    private async Task EnsureCoreTablesAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_coreTablesExist == true) return;

        var required = new[]
        {
            "employees", "stores", "positions", "shift_assignments",
            "attendance_records", "sales_transactions", "points_ledger", "fines",
        };

        var found = new HashSet<string>(StringComparer.Ordinal);
        await using (var cmd = new NpgsqlCommand(
            @"SELECT table_name FROM information_schema.tables
               WHERE table_schema = 'kompasos' AND table_name = ANY(@names)", conn))
        {
            cmd.Parameters.Add("@names", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = required;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                found.Add(r.GetString(0));
        }

        var missing = new List<string>();
        foreach (var name in required)
            if (!found.Contains(name)) missing.Add(name);

        _coreTablesExist = missing.Count == 0;
        if (missing.Count > 0)
            throw new NotSupportedException(
                $"Aylıq hesabat üçün lazım olan cədvəl(lər) mövcud deyil: kompasos.{string.Join(", kompasos.", missing)} " +
                "— DDL-i tətbiq et (baza Python quraşdırıcısı ilə idarə olunur, CLAUDE.md §7).");
    }

    // ─────────────── FAYL 1 — davamiyyət ───────────────

    /// <summary>
    /// Dörd sayğac üç fərqli mənbədən gəlir və hamısı <c>LEFT JOIN LATERAL</c> ilə
    /// BİR sorğuda toplanır — işçi siyahısı ƏSASDIR, sayğacı olmayan işçi sıfırla
    /// görünür (sətirdən düşmür).
    /// <para>
    /// <b>Aralığın hər iki ucu DAXİLDİR:</b> <c>BETWEEN @start AND @end</c> — bir günlük
    /// aralıq həmin günün sətrini qaytarır (<see cref="ReportRange.DayCount"/> ilə eyni
    /// semantika).
    /// </para>
    /// <para>
    /// <b>Lateral alt-sorğularda <c>tenant_id</c> şərti niyə yoxdur:</b> onlar
    /// <c>sa.employee_id = e.id</c> ilə bağlanır və <c>e</c> onsuz da tenant-süzülüb;
    /// <c>employee_id</c> qlobal unikal UUID-dir, ona görə əlavə şərt yalnız planı
    /// ağırlaşdırardı, izolyasiyaya heç nə əlavə etməzdi.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<EmployeeAttendanceFacts>> LoadAttendanceFactsAsync(
        TenantScope tenantScope, ReportRange range, IReadOnlyCollection<Guid>? storeIds = null, CancellationToken ct = default)
    {
        AssertNotRoot(tenantScope, "report.attendance_facts");
        if (range is null) throw new ArgumentNullException(nameof(range));

        var list = new List<EmployeeAttendanceFacts>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        // Bağlantı konfiqurasiya olunmayıb → BOŞ siyahı (fail-silent DEYİL: bu, «heç bir
        // baza qoşulmayıb» halıdır və eyni qərar bütün Supabase adapterlərində verilib;
        // sorğu xətası isə UDULMUR — aşağıdakı gövdədə heç bir catch yoxdur).
        if (src is null)
        {
            _log.LogWarning("Aylıq hesabat: Postgres DSN konfiqurasiya olunmayıb — davamiyyət faktları boş qaytarıldı.");
            return list;
        }

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureCoreTablesAsync(session.Connection, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(@"
            SELECT e.id                                    AS employee_id,
                   (e.first_name || ' ' || e.last_name)    AS full_name,
                   COALESCE(s.name, '—')                   AS store_name,
                   COALESCE(p.name_az, '—')                AS position_name,
                   COALESCE(plan.norm_days, 0)             AS norm_work_days,
                   COALESCE(fact.worked_days, 0)           AS actual_worked_days,
                   COALESCE(plan.off_days, 0)              AS off_days,
                   COALESCE(fact.absences, 0)              AS unauthorized_absences
            FROM kompasos.employees e
            LEFT JOIN kompasos.stores s    ON s.id = e.store_id
            LEFT JOIN kompasos.positions p ON p.id = e.position_id
            LEFT JOIN LATERAL (
                SELECT count(*) FILTER (WHERE NOT sa.is_off_day) AS norm_days,
                       count(*) FILTER (WHERE sa.is_off_day)     AS off_days
                FROM kompasos.shift_assignments sa
                WHERE sa.employee_id = e.id
                  AND sa.shift_date BETWEEN @start AND @end
            ) plan ON TRUE
            LEFT JOIN LATERAL (
                SELECT count(*) FILTER (WHERE ar.check_in_status = 'VERIFIED') AS worked_days,
                       count(*) FILTER (WHERE ar.is_unauthorized_absence)      AS absences
                FROM kompasos.attendance_records ar
                WHERE ar.employee_id = e.id
                  AND ar.work_date BETWEEN @start AND @end
            ) fact ON TRUE
            WHERE e.tenant_id = @tenantId
              AND (@storeIds::uuid[] IS NULL OR e.store_id = ANY(@storeIds::uuid[]))
            ORDER BY s.name NULLS LAST, e.last_name, e.first_name", session.Connection);

        AddRangeParameters(cmd, range, tenantScope, storeIds);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new EmployeeAttendanceFacts(
                EmployeeId: r.GetGuid(0),
                FullName: r.GetString(1),
                StoreName: r.GetString(2),
                PositionName: r.GetString(3),
                // count(*) `bigint` qaytarır; COALESCE(bigint, 0) da bigint-dir —
                // GetInt32 burada InvalidCastException verərdi.
                NormWorkDays: checked((int)r.GetInt64(4)),
                ActualWorkedDays: checked((int)r.GetInt64(5)),
                OffDays: checked((int)r.GetInt64(6)),
                UnauthorizedAbsences: checked((int)r.GetInt64(7))));
        }
        return list;
    }

    // ─────────────── FAYL 2 — satış/xal ───────────────

    /// <summary>
    /// Premiya &amp; Cərimə hesabatının SATIŞ tərəfi. Cərimə BURAYA qatılmır — hansı
    /// cərimənin tutula biləcəyi domen qaydasıdır (<see cref="Fine.IsExportable"/>).
    /// <para>
    /// <b><c>points_ledger</c>-dən yalnız <c>ACTIVE</c>:</b> <c>REVERSED</c> (uğurlu xal
    /// etirazı) və <c>CORRECTED</c> xallar premiyaya getməməlidir — cərimə tərəfindəki
    /// <c>REVERSED</c> qaydası ilə eyni məntiq (bölmə 6).
    /// </para>
    /// <para>
    /// <b><c>pl.created_at::date</c> — Python ilə HƏRFƏN eyni, qəsdən:</b> bu çevirmə
    /// sessiya saat qurşağından asılıdır və <c>period_start</c> sütunu daha sabit
    /// alternativ olardı. Dəyişdirilmədi, çünki eyni bazadan çıxan Python və C# hesabatları
    /// sərhəd günlərində FƏRQLİ rəqəm verərdi (CLAUDE.md §7 — iki port bir baza).
    /// Sərhəd sürüşməsi riski migration-architect-ə bildirilib.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<EmployeeSalesFacts>> LoadSalesFactsAsync(
        TenantScope tenantScope, ReportRange range, IReadOnlyCollection<Guid>? storeIds = null, CancellationToken ct = default)
    {
        AssertNotRoot(tenantScope, "report.sales_facts");
        if (range is null) throw new ArgumentNullException(nameof(range));

        var list = new List<EmployeeSalesFacts>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            _log.LogWarning("Aylıq hesabat: Postgres DSN konfiqurasiya olunmayıb — satış faktları boş qaytarıldı.");
            return list;
        }

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureCoreTablesAsync(session.Connection, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(@"
            SELECT e.id                                    AS employee_id,
                   (e.first_name || ' ' || e.last_name)    AS full_name,
                   COALESCE(s.name, '—')                   AS store_name,
                   COALESCE(sales.gross, 0)                AS gross_sales,
                   COALESCE(points.earned, 0)              AS earned_points
            FROM kompasos.employees e
            LEFT JOIN kompasos.stores s ON s.id = e.store_id
            LEFT JOIN LATERAL (
                SELECT COALESCE(sum(st.gross_amount), 0) AS gross
                FROM kompasos.sales_transactions st
                WHERE st.employee_id = e.id
                  AND st.transaction_date BETWEEN @start AND @end
            ) sales ON TRUE
            LEFT JOIN LATERAL (
                SELECT COALESCE(sum(pl.delta_points), 0) AS earned
                FROM kompasos.points_ledger pl
                WHERE pl.employee_id = e.id
                  AND pl.status = 'ACTIVE'
                  AND pl.created_at::date BETWEEN @start AND @end
            ) points ON TRUE
            WHERE e.tenant_id = @tenantId
              AND (@storeIds::uuid[] IS NULL OR e.store_id = ANY(@storeIds::uuid[]))
            ORDER BY s.name NULLS LAST, e.last_name, e.first_name", session.Connection);

        AddRangeParameters(cmd, range, tenantScope, storeIds);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new EmployeeSalesFacts(
                EmployeeId: r.GetGuid(0),
                FullName: r.GetString(1),
                StoreName: r.GetString(2),
                GrossSales: r.GetDecimal(3),
                EarnedPoints: checked((int)r.GetInt64(4))));
        }
        return list;
    }

    // ─────────────── FAYL 2 — cərimələr (SÜZÜLMƏMİŞ) ───────────────

    /// <summary>
    /// Aralığa düşən BÜTÜN cərimələr — <see cref="Fine.IsExportable"/> BURADA
    /// TƏTBİQ OLUNMUR (müqavilə şərhi: SQL-də təkrar yazılsaydı iki mənbə yaranardı).
    /// Artıq ixrac olunmuş və etirazı açıq sətirlər DƏ qayıdır ki, use case onları
    /// sayıb xəbərdarlıq cümləsinə çevirə bilsin.
    /// <para>
    /// <b>Süzgəc <c>fine_date</c> üzərindədir, <c>created_at</c> üzərində YOX:</b>
    /// <c>fine_date</c> hadisənin baş verdiyi GÜNDÜR; sətrin bazaya yazıldığı an isə
    /// gecikə bilər (offline bufer flush-ı). Aylıq icmalın hadisə gününə görə
    /// qruplaşdığı <see cref="SupabaseFineRepository"/>-də də sənədləşdirilib.
    /// </para>
    /// <para>
    /// <b>Sətir oxunuşu təkrar YAZILMIR:</b> <see cref="SupabaseFineRepository.SelectColumnsFor"/>
    /// və <see cref="SupabaseFineRepository.ReadFine"/> yenidən istifadə olunur —
    /// <c>has_open_appeal</c> EXISTS şərti, enum çevirmələri və <c>created_at → IssuedAt</c>
    /// qərarı iki yerdə saxlanılsaydı biri dəyişəndə digəri sükutla köhnə qalardı.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<Fine>> LoadFinesForRangeAsync(
        TenantScope tenantScope, ReportRange range, IReadOnlyCollection<Guid>? storeIds = null, CancellationToken ct = default)
    {
        AssertNotRoot(tenantScope, "report.fines_for_range");
        if (range is null) throw new ArgumentNullException(nameof(range));

        var list = new List<Fine>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            _log.LogWarning("Aylıq hesabat: Postgres DSN konfiqurasiya olunmayıb — cərimə siyahısı boş qaytarıldı.");
            return list;
        }

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureCoreTablesAsync(session.Connection, ct).ConfigureAwait(false);

        var hasAttendanceColumn = await HasFinesAttendanceColumnAsync(session.Connection, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(
            SupabaseFineRepository.SelectColumnsFor(hasAttendanceColumn) + @"
             WHERE f.fine_date BETWEEN @start AND @end
               AND f.tenant_id = @tenantId
               AND (@storeIds::uuid[] IS NULL OR f.store_id = ANY(@storeIds::uuid[]))
             ORDER BY f.created_at", session.Connection);

        AddRangeParameters(cmd, range, tenantScope, storeIds);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(SupabaseFineRepository.ReadFine(r));
        return list;
    }

    // ─────────────── «Qeyd» sütunu ───────────────

    /// <summary>
    /// İşçi → «Qeyd» mətni. Mənbə <c>kompasos.export_manual_corrections</c>-dır —
    /// audit-li əl düzəlişləri (müəllif + səbəb + vaxt ilə). Ayrıca «sərbəst qeyd»
    /// cədvəli QƏSDƏN yoxdur (müqavilə şərhi).
    /// <para>
    /// <b><c>export_type</c> ÜZRƏ SÜZGƏC YOXDUR — qəsdən:</b> müqavilədə belə parametr
    /// yoxdur (hər iki fayl eyni «Qeyd» sütununu daşıyır) və mövcud iki yazıcı FƏRQLİ
    /// dəyər yazır — Python <c>"DAVAMIYYET"</c>/<c>"BONUS_CERIME"</c>
    /// (<c>domain/value_objects/export_corrections.py</c>), C# <see cref="ExportPreflightUseCase"/>
    /// isə defolt <c>"attendance"</c>. Süzgəc qoyulsaydı, hansı dəyəri seçsək digər
    /// yazıcının qeydləri SÜKUTLA itərdi. Uyğunsuzluq migration-architect-ə bildirilib;
    /// düzələnə qədər HEÇ BİR qeyd itmir.
    /// </para>
    /// <para>
    /// <b>Cədvəl yoxdursa BOŞ lüğət (istisna YOX):</b> müqavilənin açıq tələbi — sütun
    /// yaranır, xanalar boş qalır. Bu, digər metodlardakı fail-loud qərarından FƏRQLİDİR
    /// və səbəb var: qeydin olmaması hesabatın RƏQƏMLƏRİNİ dəyişmir.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, string>> LoadExportNotesAsync(
        TenantScope tenantScope, ReportRange range, CancellationToken ct = default)
    {
        AssertNotRoot(tenantScope, "report.export_notes");
        if (range is null) throw new ArgumentNullException(nameof(range));

        var empty = new Dictionary<Guid, string>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            _log.LogWarning("Aylıq hesabat: Postgres DSN konfiqurasiya olunmayıb — «Qeyd» sütunu boş qaytarıldı.");
            return empty;
        }

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);

        if (_notesTableExists is null)
        {
            await using var probe = new NpgsqlCommand(
                @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                                  WHERE table_schema = 'kompasos'
                                    AND table_name = 'export_manual_corrections')", session.Connection);
            _notesTableExists = (bool)(await probe.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        }
        if (_notesTableExists == false)
        {
            _log.LogInformation(
                "kompasos.export_manual_corrections cədvəli yoxdur — «Qeyd» sütunu boş çıxarılır (müqavilə tələbi).");
            return empty;
        }

        // Qruplaşdırma SQL-də DEYİL, burada: mətn birləşdirmə qaydası
        // (`ExportNoteText.Join`) Python `export_preflight.notes_for()` ilə eyni olmalıdır
        // və `string_agg` ilə SQL-də təkrarlansaydı ikinci mənbə yaranardı.
        var parts = new Dictionary<Guid, List<string>>();
        await using (var cmd = new NpgsqlCommand(@"
            SELECT employee_id, field, old_value, new_value
            FROM kompasos.export_manual_corrections
            WHERE tenant_id = @tenantId
              AND target_date BETWEEN @start AND @end
            ORDER BY corrected_at", session.Connection))
        {
            cmd.Parameters.Add("@start", NpgsqlDbType.Date).Value = range.Start;
            cmd.Parameters.Add("@end", NpgsqlDbType.Date).Value = range.End;
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;

            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                var employeeId = r.GetGuid(0);
                if (!parts.TryGetValue(employeeId, out var bucket))
                    parts[employeeId] = bucket = new List<string>();
                bucket.Add(ExportNoteText.SummaryAz(
                    field: r.GetString(1),
                    oldValue: r.IsDBNull(2) ? null : r.GetString(2),
                    newValue: r.IsDBNull(3) ? null : r.GetString(3)));
            }
        }

        var notes = new Dictionary<Guid, string>(parts.Count);
        foreach (var pair in parts)
            notes[pair.Key] = ExportNoteText.Join(pair.Value);
        return notes;
    }

    // ─────────────── köməkçilər ───────────────

    /// <summary>
    /// Dörd metodun ORTAQ parametr dəsti. Ayrı köməkçi olması qəsdəndir: aralığın
    /// hər iki ucunun DAXİL olması və <c>storeIds</c>-in <c>null</c> → «bütün mağazalar»
    /// semantikası bir yerdə qərar verilir; hər sorğuda təkrar yazılsaydı biri
    /// dəyişəndə digəri sükutla fərqlənərdi.
    /// </summary>
    private static void AddRangeParameters(
        NpgsqlCommand cmd, ReportRange range, TenantScope tenantScope, IReadOnlyCollection<Guid>? storeIds)
    {
        cmd.Parameters.Add("@start", NpgsqlDbType.Date).Value = range.Start;
        cmd.Parameters.Add("@end", NpgsqlDbType.Date).Value = range.End;
        // Root qapıdan keçmir (AssertNotRoot), ona görə burada həmişə real tenant UUID-si var.
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        // NULL massiv → süzgəc tətbiq olunmur (tenant-in BÜTÜN mağazaları).
        // Dolu massiv → yalnız sadalanan mağazalar (bir element = tək mağaza, çox element = brend qrupu).
        // BOŞ massiv «hamısı» DEYİL: `= ANY('{}')` heç bir sətir qaytarmır — mağazasız brend üçün
        // istifadəçi boş hesabat görməlidir, bütün şirkətin datasını yox.
        cmd.Parameters.Add("@storeIds", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value =
            storeIds is null ? DBNull.Value : System.Linq.Enumerable.ToArray(storeIds);
    }
}

/// <summary>
/// <see cref="TenantScope.Root"/> BU PORTDA QADAĞANDIR (müqavilə şərhi, §TENANT İZOLYASİYASI).
/// <para>
/// <b>Niyə digər repolardan FƏRQLİ (orada Root cross-tenant oxu üçün açıqdır):</b> onlar
/// <i>sətir</i> qaytarır — vendor analitikası bir neçə tenant-in sətrini görə bilər və audit
/// izində Master aktoru ilə birgə görünür. Bu port isə <i>bir sənəd</i> — Excel faylı — qurur.
/// Root ilə çağırılsaydı, iki müştərinin işçiləri EYNİ mühasibat faylında qarışardı; bu,
/// analitik oxu deyil, məlumat sızmasıdır və faylı alan adam sızmanın baş verdiyini heç vaxt
/// bilməzdi.
/// </para>
/// <para>
/// Sükutla boş siyahı qaytarmaq SEÇİLMƏDİ: «hesabat boş çıxdı» səhvi «Root ilə çağırdın»
/// səbəbini gizlədərdi. Fail-closed + açıq mesaj.
/// </para>
/// <para>
/// <b>Niyə ayrıca sinif:</b> qayda həm Supabase, həm InMemory provider üçün EYNİ olmalıdır,
/// lakin InMemory <see cref="TenantScopedRepositoryBase"/>-dən törəmir (Npgsql sessiyası yoxdur).
/// Test yolunun Root-u qəbul etməsi qaydanı yalnız istehsalatda tutulan hala çevirərdi.
/// </para>
/// </summary>
internal static class MonthlyReportScope
{
    public static void AssertNotRoot(TenantScope tenantScope, string operation)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        if (tenantScope.IsRoot)
            throw new ArgumentException(
                $"Aylıq hesabat Root scope ilə qurula bilməz ({operation}) — hesabat bir tenant-in " +
                "sənədidir, cross-tenant sətirlərin bir faylda qarışması məlumat sızmasıdır.",
                nameof(tenantScope));
    }
}

/// <summary>
/// Excel «Qeyd» sütununun MƏTN qaydası — Python
/// <c>export_corrections.py::ExportCorrection.summary_az</c> +
/// <c>export_preflight.py::notes_for</c> köçürməsi.
/// <para>
/// <b>Niyə ayrıca sinif:</b> eyni mətni həm Supabase, həm InMemory provider qurur.
/// İki yerdə yazılsaydı, offline/test yolu ilə canlı yol fərqli «Qeyd» verərdi və
/// fərq yalnız faylı açan mühasibə görünərdi.
/// </para>
/// </summary>
internal static class ExportNoteText
{
    /// <summary><c>CORRECTABLE_FIELDS</c>-in Azərbaycanca etiketləri (Python ilə hərfən eyni).
    /// <c>QEYD</c> siyahıda YOXDUR — o, rəqəmi dəyişmir, mətni birbaşa yazılır.</summary>
    private static readonly Dictionary<string, string> LabelsAz = new(StringComparer.Ordinal)
    {
        ["NORMA_GUN"] = "Norma iş günləri",
        ["FAKTIKI_GUN"] = "Faktiki işlənilən gün",
        ["OFF_DAY"] = "Off-day sayı",
        ["ICAZESIZ_QAYIB"] = "İcazəsiz qayıb",
    };

    /// <summary>Sərbəst mətn sahəsi — dəyəri olduğu kimi «Qeyd» sütununa düşür.</summary>
    public const string NoteField = "QEYD";

    /// <summary>
    /// Bir işçinin bir neçə düzəlişini birləşdirən ayırıcı. Vergül DEYİL: səbəb/qeyd
    /// mətnində vergül OLA BİLƏR və sərhəd itərdi (Python <c>notes_for</c> ilə eyni).
    /// </summary>
    private const string Separator = " | ";

    public static string Join(IEnumerable<string> summaries) => string.Join(Separator, summaries);

    /// <summary>«Nə nəyə çevrildi» — hazır Azərbaycan cümləsi.</summary>
    public static string SummaryAz(string field, string? oldValue, string? newValue)
    {
        var code = (field ?? string.Empty).Trim().ToUpperInvariant();
        if (code == NoteField)
            return string.IsNullOrWhiteSpace(newValue) ? "—" : newValue!;

        // Naməlum sahə kodu SƏTRİ ATMIR: yazıcı tərəf (`ExportCorrection`) onu rədd edir,
        // amma köhnə/əl ilə yazılmış sətir mövcud ola bilər. Kodun ÖZÜ göstərilir ki,
        // düzəliş faylda görünsün — sükutla itməkdənsə "naməlum sütun" görünən olsun.
        var label = LabelsAz.TryGetValue(code, out var az) ? az : code;
        var before = oldValue ?? "boş";
        var after = newValue ?? "boş";
        return $"{label}: {before} → {after}";
    }
}
