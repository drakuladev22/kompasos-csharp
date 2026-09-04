using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 3 — <see cref="DailyAttendanceSheet"/> üçün Postgres adapteri.
///
/// <para>
/// <b>NİYƏ İNDİ YAZILDI:</b> <c>IDailyAttendanceSheetRepository</c> Core-da elan olunmuşdu,
/// lakin <b>heç bir implementasiyası yox idi</b> (nə produksiya, nə test) və heç bir ekran
/// onu istifadə etmirdi. Aqreqat (<c>Confirm</c>/<c>Reopen</c>/<c>Prefill</c>) tam hazır
/// olsa da, Mağaza Menecerinin ƏSAS GÜNDƏLİK İŞ AXINI istifadəçi üçün əlçatmaz idi.
/// </para>
///
/// <para>
/// <b>CANLI SXEM</b> (schema-snapshot ilə təsdiqlənib):
/// <code>
/// kompasos.daily_attendance_sheets(
///     id uuid PK, tenant_id uuid NOT NULL, store_id uuid NOT NULL, sheet_date date NOT NULL,
///     is_confirmed bool NOT NULL, confirmed_by uuid NULL, confirmed_at timestamptz NULL,
///     manager_note text NULL, mismatch_count smallint NOT NULL,
///     created_at, updated_at timestamptz NOT NULL)
///   UNIQUE (store_id, sheet_date)   ← mağaza+gün üzrə TƏK tabel
///
/// kompasos.daily_attendance_sheet_lines(
///     id uuid PK DEFAULT gen_random_uuid(), sheet_id uuid NOT NULL, employee_id uuid NOT NULL,
///     auto_status text NOT NULL, planned_off bool NOT NULL DEFAULT false,
///     has_mismatch bool NOT NULL DEFAULT false, manager_note text NULL)
///   UNIQUE (sheet_id, employee_id)
/// </code>
/// </para>
///
/// <para>
/// <b><c>has_mismatch</c> HESABLANMIŞ dəyərdir, saxlanan bayraq DEYİL</b> — domendə
/// <see cref="SheetLine.HasMismatch"/> <c>PlannedOff</c> və <c>AutoStatus</c>-dan törəyir.
/// Sütun oxunanda İSTİFADƏ EDİLMİR (yenidən hesablanır); yalnız SQL hesabatları üçün yazılır.
/// Beləliklə iki mənbə arasında sükutlu fərq yarana bilməz.
/// </para>
///
/// <para>
/// <b>MƏLUM İTKİ — <see cref="SheetLine.LateMinutes"/>:</b> cədvəldə <c>late_minutes</c>
/// sütunu YOXDUR, ona görə saxlanmış sətir geri oxunanda gecikmə dəqiqəsi <c>0</c> olur.
/// Bu QƏSDƏN belə saxlanılır: dəyərin ƏSL mənbəyi <c>attendance_records.late_minutes</c>-dir
/// və o, daimi qalır — tabel isə həmin faktların İMZALANMIŞ SURƏTİdir. Ekran tabeli hər
/// dəfə cari faktlarla ön-doldurduğu üçün istifadəçi düzgün rəqəmi görür; miqrasiya tələb
/// edən əlavə sütun yaratmaqdansa təkrarlanan həqiqət mənbəyindən qaçılıb.
/// </para>
/// </summary>
public sealed class SupabaseDailyAttendanceSheetRepository : TenantScopedRepositoryBase, IDailyAttendanceSheetRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseDailyAttendanceSheetRepository> _log;

    public SupabaseDailyAttendanceSheetRepository(
        IConfigManager config, ILogger<SupabaseDailyAttendanceSheetRepository> log)
    {
        _config = config;
        _log = log;
    }

    // ─────────────────────────── SQL ───────────────────────────

    internal const string SheetColumns =
        @"SELECT s.id, s.tenant_id, s.store_id, s.sheet_date, s.is_confirmed,
                 s.confirmed_by, s.confirmed_at, s.manager_note
            FROM kompasos.daily_attendance_sheets s";

    internal const string LineColumns =
        @"SELECT l.employee_id, l.auto_status, l.planned_off, l.manager_note
            FROM kompasos.daily_attendance_sheet_lines l
           WHERE l.sheet_id = @sheetId
           ORDER BY l.employee_id";

    /// <summary>
    /// <c>mismatch_count</c> BURADA hesablanıb yazılır — domen onu
    /// <see cref="DailyAttendanceSheet.MismatchCount"/> kimi verir. Sütun HR xəbərdarlıq
    /// hesabatları üçün lazımdır; oxu yolunda isə həmişə yenidən hesablanır.
    /// </summary>
    internal const string UpsertSheetSql =
        @"INSERT INTO kompasos.daily_attendance_sheets
              (id, tenant_id, store_id, sheet_date, is_confirmed, confirmed_by,
               confirmed_at, manager_note, mismatch_count, created_at, updated_at)
          VALUES (@id, @tenantId, @storeId, @sheetDate, @isConfirmed, @confirmedBy,
                  @confirmedAt, @managerNote, @mismatchCount, now(), now())
          ON CONFLICT (store_id, sheet_date) DO UPDATE SET
              is_confirmed   = EXCLUDED.is_confirmed,
              confirmed_by   = EXCLUDED.confirmed_by,
              confirmed_at   = EXCLUDED.confirmed_at,
              manager_note   = EXCLUDED.manager_note,
              mismatch_count = EXCLUDED.mismatch_count,
              updated_at     = now()
          RETURNING id";

    internal const string UpsertLineSql =
        @"INSERT INTO kompasos.daily_attendance_sheet_lines
              (sheet_id, employee_id, auto_status, planned_off, has_mismatch, manager_note)
          VALUES (@sheetId, @employeeId, @autoStatus, @plannedOff, @hasMismatch, @managerNote)
          ON CONFLICT (sheet_id, employee_id) DO UPDATE SET
              auto_status  = EXCLUDED.auto_status,
              planned_off  = EXCLUDED.planned_off,
              has_mismatch = EXCLUDED.has_mismatch,
              manager_note = EXCLUDED.manager_note";

    /// <summary>
    /// Tabeldən ÇIXARILMIŞ sətirlər silinir — işçi həmin gün üçün artıq siyahıda deyilsə
    /// (məs. başqa mağazaya köçürülüb) köhnə sətir qalsaydı tabel iki yerdə görünərdi.
    /// </summary>
    internal const string DeleteRemovedLinesSql =
        @"DELETE FROM kompasos.daily_attendance_sheet_lines
           WHERE sheet_id = @sheetId
             AND NOT (employee_id = ANY(@keep))";

    // ─────────────────────────── oxu ───────────────────────────

    public async Task<DailyAttendanceSheet?> GetForDayAsync(
        TenantScope tenantScope, Guid storeId, DateOnly sheetDate, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);

        DailyAttendanceSheetHeader header;
        await using (var cmd = new NpgsqlCommand(
            SheetColumns + " WHERE s.store_id = @storeId AND s.sheet_date = @sheetDate",
            session.Connection))
        {
            cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = storeId;
            cmd.Parameters.Add("@sheetDate", NpgsqlDbType.Date).Value = sheetDate;

            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
            header = ReadHeader(r);
        }

        // Sorğuda `tenant_id` filtri YOXDUR, çünki UNIQUE (store_id, sheet_date) onsuz da
        // qlobal unikal açardır. Əvəzində oxunan sətrin sahibi AÇIQ yoxlanır — belədə
        // yad tenant-in mağaza id-si ilə gələn sorğu boş nəticə deyil, GÖRÜNƏN pozuntu verir.
        AssertTenantMatch(tenantScope, header.TenantId, "attendance_sheet.get_for_day");

        var lines = await LoadLinesAsync(session.Connection, header.Id, ct).ConfigureAwait(false);
        return Rehydrate(header, lines);
    }

    /// <summary>
    /// Təsdiqlənməmiş tabellər — HR-ın «filan mağaza 3 gündür tabel imzalamayıb»
    /// xəbərdarlığının mənbəyi.
    /// <para>
    /// <b>Diqqət:</b> sorğu YALNIZ mövcud sətirləri qaytarır. Heç vaxt açılmamış gün üçün
    /// sətir də yoxdur, ona görə «tabel ümumiyyətlə yaradılmayıb» halı burada GÖRÜNMÜR —
    /// onu aşkarlamaq üçün gözlənilən (mağaza × gün) matrisi ilə müqayisə lazımdır.
    /// Bu, çağıranın işidir; port sükutla «hər şey qaydasındadır» deməsin deyə qeyd edilib.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<DailyAttendanceSheet>> ListUnconfirmedAsync(
        TenantScope tenantScope, DateOnly upToInclusive, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return Array.Empty<DailyAttendanceSheet>();
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);

        var headers = new List<DailyAttendanceSheetHeader>();
        await using (var cmd = new NpgsqlCommand(
            SheetColumns + @" WHERE s.is_confirmed = false AND s.sheet_date <= @upTo
                              ORDER BY s.sheet_date, s.store_id",
            session.Connection))
        {
            cmd.Parameters.Add("@upTo", NpgsqlDbType.Date).Value = upToInclusive;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false)) headers.Add(ReadHeader(r));
        }

        var result = new List<DailyAttendanceSheet>(headers.Count);
        foreach (var header in headers)
        {
            AssertTenantMatch(tenantScope, header.TenantId, "attendance_sheet.list_unconfirmed");
            var lines = await LoadLinesAsync(session.Connection, header.Id, ct).ConfigureAwait(false);
            result.Add(Rehydrate(header, lines));
        }
        return result;
    }

    private static DailyAttendanceSheetHeader ReadHeader(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), DateOnly.FromDateTime(r.GetDateTime(3)),
            r.GetBoolean(4),
            r.IsDBNull(5) ? null : r.GetGuid(5),
            r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6).ToUniversalTime(),
            r.IsDBNull(7) ? null : r.GetString(7));

    private static async Task<List<SheetLine>> LoadLinesAsync(
        NpgsqlConnection connection, Guid sheetId, CancellationToken ct)
    {
        var lines = new List<SheetLine>();
        await using var cmd = new NpgsqlCommand(LineColumns, connection);
        cmd.Parameters.Add("@sheetId", NpgsqlDbType.Uuid).Value = sheetId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            lines.Add(new SheetLine(
                EmployeeId: r.GetGuid(0),
                AutoStatus: FromDbStatus(r.GetString(1)),
                PlannedOff: r.GetBoolean(2),
                ManagerNote: r.IsDBNull(3) ? null : r.GetString(3)));
        }
        return lines;
    }

    private static DailyAttendanceSheet Rehydrate(
        DailyAttendanceSheetHeader header, IEnumerable<SheetLine> lines) =>
        new(header.Id, header.TenantId, header.StoreId, header.SheetDate,
            lines, header.IsConfirmed, header.ConfirmedBy, header.ConfirmedAt, header.ManagerNote);

    // ─────────────────────────── yazı ───────────────────────────

    /// <summary>
    /// Başlıq + sətirlər TƏK TRANZAKSİYADA yazılır.
    /// <para>
    /// <b>Niyə tranzaksiya məcburidir:</b> başlıq «təsdiqlənib» yazılıb, sətirlər isə
    /// yazılmasaydı, tabel imzalanmış, lakin BOŞ görünərdi — imzanın nəyi təsdiqlədiyi
    /// itərdi. Bu, audit-kritik sənəddir (CLAUDE.md).
    /// </para>
    /// </summary>
    public async Task SaveAsync(TenantScope tenantScope, DailyAttendanceSheet sheet, CancellationToken ct = default)
    {
        if (sheet is null) throw new ArgumentNullException(nameof(sheet));
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, sheet.TenantId, "attendance_sheet.save");

        // Fail-closed: DSN yoxdursa sükutla `return` etmək «tabel təsdiqləndi» görünüşü
        // yaradardı, halbuki heç nə saxlanılmayıb.
        var src = await GetSourceAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — gündəlik tabel saxlanmadı.");

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var tx = await session.Connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        Guid sheetId;
        await using (var cmd = new NpgsqlCommand(UpsertSheetSql, session.Connection, tx))
        {
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = sheet.Id;
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = sheet.TenantId;
            cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = sheet.StoreId;
            cmd.Parameters.Add("@sheetDate", NpgsqlDbType.Date).Value = sheet.SheetDate;
            cmd.Parameters.Add("@isConfirmed", NpgsqlDbType.Boolean).Value = sheet.IsConfirmed;
            cmd.Parameters.Add("@confirmedBy", NpgsqlDbType.Uuid).Value =
                sheet.ConfirmedBy.HasValue ? sheet.ConfirmedBy.Value : DBNull.Value;
            cmd.Parameters.Add("@confirmedAt", NpgsqlDbType.TimestampTz).Value =
                sheet.ConfirmedAt.HasValue ? sheet.ConfirmedAt.Value : (object)DBNull.Value;
            cmd.Parameters.Add("@managerNote", NpgsqlDbType.Text).Value =
                (object?)sheet.ManagerNote ?? DBNull.Value;
            cmd.Parameters.Add("@mismatchCount", NpgsqlDbType.Smallint).Value = (short)sheet.MismatchCount;

            // `RETURNING id` — UNIQUE (store_id, sheet_date) səbəbindən mövcud sətrin id-si
            // aqreqatınkindən FƏRQLİ ola bilər (başqa sessiya əvvəl yaradıbsa). Sətirlər
            // MƏHZ bu id-yə bağlanmalıdır, əks halda onlar sahibsiz qalardı.
            var returned = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            sheetId = returned is Guid g ? g : sheet.Id;
        }

        var keep = new List<Guid>(sheet.Lines.Count);
        foreach (var line in sheet.Lines)
        {
            keep.Add(line.EmployeeId);
            await using var cmd = new NpgsqlCommand(UpsertLineSql, session.Connection, tx);
            cmd.Parameters.Add("@sheetId", NpgsqlDbType.Uuid).Value = sheetId;
            cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = line.EmployeeId;
            cmd.Parameters.Add("@autoStatus", NpgsqlDbType.Text).Value = ToDbStatus(line.AutoStatus);
            cmd.Parameters.Add("@plannedOff", NpgsqlDbType.Boolean).Value = line.PlannedOff;
            cmd.Parameters.Add("@hasMismatch", NpgsqlDbType.Boolean).Value = line.HasMismatch;
            cmd.Parameters.Add("@managerNote", NpgsqlDbType.Text).Value =
                (object?)line.ManagerNote ?? DBNull.Value;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var cmd = new NpgsqlCommand(DeleteRemovedLinesSql, session.Connection, tx))
        {
            cmd.Parameters.Add("@sheetId", NpgsqlDbType.Uuid).Value = sheetId;
            cmd.Parameters.Add("@keep", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value = keep.ToArray();
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        _log.LogInformation(
            "ATTENDANCE_SHEET_SAVED store={Store} date={Date} lines={Lines} confirmed={Confirmed}",
            sheet.StoreId, sheet.SheetDate, sheet.Lines.Count, sheet.IsConfirmed);
    }

    // ─────────────────────────── mapping ───────────────────────────

    /// <summary>
    /// Enum → DB mətn. Sütun sərbəst <c>text</c>-dir (CHECK yoxdur), ona görə YEGANƏ
    /// müdafiə budur: naməlum üzv sükutla yazılmır, istisna atılır. Əks halda gələcəkdə
    /// əlavə olunan status DB-yə düşər, geri oxunanda isə tanınmazdı.
    /// </summary>
    internal static string ToDbStatus(AutoAttendanceStatus status) => status switch
    {
        AutoAttendanceStatus.Verified => "VERIFIED",
        AutoAttendanceStatus.Late => "LATE",
        AutoAttendanceStatus.Outside => "OUTSIDE",
        AutoAttendanceStatus.Absent => "ABSENT",
        AutoAttendanceStatus.OffDay => "OFF_DAY",
        AutoAttendanceStatus.Pending => "PENDING",
        AutoAttendanceStatus.Unplanned => "UNPLANNED",
        AutoAttendanceStatus.AnnualLeave => "ANNUAL_LEAVE",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Naməlum davamiyyət statusu."),
    };

    internal static AutoAttendanceStatus FromDbStatus(string raw) => raw switch
    {
        "VERIFIED" => AutoAttendanceStatus.Verified,
        "LATE" => AutoAttendanceStatus.Late,
        "OUTSIDE" => AutoAttendanceStatus.Outside,
        "ABSENT" => AutoAttendanceStatus.Absent,
        "OFF_DAY" => AutoAttendanceStatus.OffDay,
        "PENDING" => AutoAttendanceStatus.Pending,
        "UNPLANNED" => AutoAttendanceStatus.Unplanned,
        "ANNUAL_LEAVE" => AutoAttendanceStatus.AnnualLeave,
        // Sükutla `Absent`-ə düşmək İŞÇİYƏ ZİYANDIR — naməlum status qayıb kimi
        // sayılıb maaşdan gün silərdi. Fail-loud.
        _ => throw new InvalidOperationException(
            $"`daily_attendance_sheet_lines.auto_status` naməlum dəyər daşıyır: «{raw}»."),
    };

    private sealed record DailyAttendanceSheetHeader(
        Guid Id, Guid TenantId, Guid StoreId, DateOnly SheetDate,
        bool IsConfirmed, Guid? ConfirmedBy, DateTimeOffset? ConfirmedAt, string? ManagerNote);

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
            {
                _log.LogWarning("Postgres DSN yoxdur — gündəlik tabel repozitoriyası işləmir.");
                return null;
            }
        return src;
    }
}
