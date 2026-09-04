using System;
using System.Collections.Generic;
using System.Linq;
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
/// FAZA 6 / Y-27 — <c>kompasos.attendance_records</c> üzərində <see cref="IAttendanceRepository"/>.
///
/// <para>
/// <b>Nə sınmışdı:</b> portun HEÇ BİR implementasiyası yox idi (yeganə istinad
/// <c>KioskViewModel</c>-dəki «implementasiyası yoxdur» şərhi idi). Nəticədə
/// <c>AttendanceRecord.AssessLateness</c>, <c>MarkUnauthorizedAbsence</c> və
/// <c>EscalateTimeout</c> — üçü də tam yazılmış domen məntiqi — produksiyada HEÇ VAXT
/// icra olunmurdu: gecikmə tabelə düşmür, icazəsiz qayıb işarələnmir, təsdiq gözləyən
/// sətir eskalasiya olunmurdu.
/// </para>
///
/// <para>
/// <b>Sütunlar canlı sxemlə hərfən uyğundur</b> (21 sütun). <c>created_at</c>/<c>updated_at</c>
/// GÖNDƏRİLMİR — trigger onları özü yazır (TIME-1: sətrin vaxt-möhürü müştəri saatından
/// deyil, serverdən gəlməlidir). <c>sync_status</c> da göndərilmir: defolt <c>'SYNCED'</c>-dir
/// və onu buradan yazmaq offline drenaj mexanizminin qərarını üstələyərdi.
/// </para>
///
/// <para>
/// <b>Upsert açarı <c>(employee_id, work_date)</c>-dir</b> — cədvəldəki UNIQUE ilə eyni.
/// <c>id</c> üzrə <c>ON CONFLICT</c> yazsaydıq, eyni işçi/gün üçün ikinci sətir cəhdi
/// <c>23505</c> ilə çökərdi (kiosk ikiqat klik = adi hal).
/// </para>
/// </summary>
public sealed class SupabaseAttendanceRepository : TenantScopedRepositoryBase, IAttendanceRepository
{
    private readonly IConfigManager _config;
    private readonly IAmbientTenantContext _ambient;
    private readonly ILogger<SupabaseAttendanceRepository> _log;
    private bool? _tableExists;

    /// <param name="ambient">
    /// Port imzaları (<c>GetForDayAsync(employeeId, workDate)</c>) tenant DAŞIMIR — onlar
    /// Batch B refactor-una qədər belə qalır. Sətri tapmaq üçün lazım olan kirayəçi
    /// kontekstini bu port verir; kontekst yoxdursa əməliyyat FAIL-CLOSED dayanır.
    /// </param>
    public SupabaseAttendanceRepository(
        IConfigManager config,
        IAmbientTenantContext ambient,
        ILogger<SupabaseAttendanceRepository> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>Oxu sütunları — SIRA <see cref="Read"/>-in ordinal-larına bağlıdır.</summary>
    public const string SelectColumns = @"
        SELECT id, tenant_id, employee_id, store_id, work_date, check_in_status,
               requested_at, verified_at, verified_by, reject_reason, rejected_at,
               is_late, late_minutes, is_unauthorized_absence, ntp_verified, escalated_at
          FROM kompasos.attendance_records";

    public const string SelectForDaySql = SelectColumns + @"
         WHERE employee_id = @employeeId AND work_date = @workDate AND tenant_id = @tenantId";

    /// <summary>
    /// SEC-003 — sətir kilidi. <c>[Təsdiq]</c> və <c>[Rədd]</c> düymələri EYNİ sətrə yazır;
    /// kilidsiz oxu ilə yazı arasındakı pəncərədə ikinci operatorun qərarı birincisini
    /// sükutla üstələyərdi.
    /// <para>
    /// <c>NOWAIT</c> QƏSDƏN İSTİFADƏ EDİLMİR: ikinci operator gözləsin və nəticəni GÖRSÜN
    /// (aqreqat «status PENDING olmalıdır» ilə rədd edəcək) — dərhal xəta atsaydıq,
    /// istifadəçi səbəbini bilmədən «yenidən cəhd edin» görərdi.
    /// </para>
    /// </summary>
    public const string SelectForDayForUpdateSql = SelectForDaySql + " FOR UPDATE";

    public const string SelectPendingSql = SelectColumns + @"
         WHERE tenant_id = @tenantId
           AND store_id = ANY(@storeIds)
           AND check_in_status = 'PENDING_VERIFICATION'
         ORDER BY requested_at";

    public const string SelectExpectedOnSql = SelectColumns + @"
         WHERE tenant_id = @tenantId AND work_date = @workDate
         ORDER BY store_id, employee_id";

    public const string UpsertSql = @"
        INSERT INTO kompasos.attendance_records
            (id, tenant_id, employee_id, store_id, work_date, check_in_status,
             requested_at, verified_at, verified_by, reject_reason, rejected_at,
             is_late, late_minutes, is_unauthorized_absence, ntp_verified, escalated_at)
        VALUES (@id, @tenantId, @employeeId, @storeId, @workDate, @status::kompasos.check_in_status,
                @requestedAt, @verifiedAt, @verifiedBy, @rejectReason, @rejectedAt,
                @isLate, @lateMinutes, @isAbsence, @ntpVerified, @escalatedAt)
        ON CONFLICT (employee_id, work_date) DO UPDATE SET
            check_in_status         = EXCLUDED.check_in_status,
            requested_at            = EXCLUDED.requested_at,
            verified_at             = EXCLUDED.verified_at,
            verified_by             = EXCLUDED.verified_by,
            reject_reason           = EXCLUDED.reject_reason,
            rejected_at             = EXCLUDED.rejected_at,
            is_late                 = EXCLUDED.is_late,
            late_minutes            = EXCLUDED.late_minutes,
            is_unauthorized_absence = EXCLUDED.is_unauthorized_absence,
            ntp_verified            = EXCLUDED.ntp_verified,
            escalated_at            = EXCLUDED.escalated_at,
            updated_at              = now()";

    public async Task<AttendanceRecord?> GetForDayAsync(
        Guid employeeId, DateOnly workDate, CancellationToken ct = default) =>
        await GetForDayCoreAsync(employeeId, workDate, forUpdate: false, ct).ConfigureAwait(false);

    public async Task<AttendanceRecord?> GetForDayForUpdateAsync(
        Guid employeeId, DateOnly workDate, CancellationToken ct = default) =>
        await GetForDayCoreAsync(employeeId, workDate, forUpdate: true, ct).ConfigureAwait(false);

    private async Task<AttendanceRecord?> GetForDayCoreAsync(
        Guid employeeId, DateOnly workDate, bool forUpdate, CancellationToken ct)
    {
        var tenant = RequireTenant("attendance.get_for_day");
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;

        await using var session = await src.OpenScopedAsync(tenant.Scope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);

        // `FOR UPDATE` yalnız TRANZAKSİYA daxilində məna daşıyır — açıq tranzaksiyasız
        // kilid statement bitən kimi buraxılır və qoruma İLLÜZİYA olardı.
        await using var tx = forUpdate
            ? await session.Connection.BeginTransactionAsync(ct).ConfigureAwait(false)
            : null;

        await using var cmd = new NpgsqlCommand(
            forUpdate ? SelectForDayForUpdateSql : SelectForDaySql, session.Connection, tx);
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@workDate", NpgsqlDbType.Date).Value = workDate;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenant.TenantId;

        AttendanceRecord? record;
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            record = await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
        }

        if (tx is not null) await tx.CommitAsync(ct).ConfigureAwait(false);
        return record;
    }

    public async Task<IReadOnlyList<AttendanceRecord>> ListPendingVerificationAsync(
        IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default)
    {
        if (storeIds is null || storeIds.Count == 0) return Array.Empty<AttendanceRecord>();

        var tenant = RequireTenant("attendance.list_pending");
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return Array.Empty<AttendanceRecord>();

        await using var session = await src.OpenScopedAsync(tenant.Scope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(SelectPendingSql, session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenant.TenantId;
        cmd.Parameters.Add("@storeIds", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value = storeIds.ToArray();

        return await ReadAllAsync(cmd, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AttendanceRecord>> ListExpectedOnAsync(
        Guid tenantId, DateOnly workDate, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return Array.Empty<AttendanceRecord>();

        var scope = TenantScope.Create(tenantId);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(SelectExpectedOnSql, session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@workDate", NpgsqlDbType.Date).Value = workDate;

        return await ReadAllAsync(cmd, ct).ConfigureAwait(false);
    }

    public async Task SaveAsync(AttendanceRecord record, CancellationToken ct = default)
    {
        if (record is null) throw new ArgumentNullException(nameof(record));

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        // Sükutla `return` ETMİRİK: çağıran «yazıldı» sanardı və işçinin işə başlaması
        // heç yerdə qeyd olunmazdı — gün sonunda o, «icazəsiz qayıb» sayılardı.
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — davamiyyət qeydi yazılmadı.");

        var scope = TenantScope.Create(record.TenantId);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(UpsertSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = record.Id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = record.TenantId;
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = record.EmployeeId;
        cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = record.StoreId;
        cmd.Parameters.Add("@workDate", NpgsqlDbType.Date).Value = record.WorkDate;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(record.Status);
        cmd.Parameters.Add("@requestedAt", NpgsqlDbType.TimestampTz).Value = (object?)record.RequestedAt ?? DBNull.Value;
        cmd.Parameters.Add("@verifiedAt", NpgsqlDbType.TimestampTz).Value = (object?)record.VerifiedAt ?? DBNull.Value;
        cmd.Parameters.Add("@verifiedBy", NpgsqlDbType.Uuid).Value = (object?)record.VerifiedBy ?? DBNull.Value;
        cmd.Parameters.Add("@rejectReason", NpgsqlDbType.Text).Value = (object?)record.Rejection?.Reason ?? DBNull.Value;
        cmd.Parameters.Add("@rejectedAt", NpgsqlDbType.TimestampTz).Value = (object?)record.Rejection?.RejectedAt ?? DBNull.Value;
        cmd.Parameters.Add("@isLate", NpgsqlDbType.Boolean).Value = record.Lateness?.IsLate ?? false;
        cmd.Parameters.Add("@lateMinutes", NpgsqlDbType.Integer).Value = record.Lateness?.LateMinutes ?? 0;
        cmd.Parameters.Add("@isAbsence", NpgsqlDbType.Boolean).Value = record.IsUnauthorizedAbsence;
        cmd.Parameters.Add("@ntpVerified", NpgsqlDbType.Boolean).Value = record.NtpVerified;
        cmd.Parameters.Add("@escalatedAt", NpgsqlDbType.TimestampTz).Value = (object?)record.EscalatedAt ?? DBNull.Value;

        var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        // Sıfır sətir = RLS yazını süzdü (səhv scope). Sükutla keçmək «işə başladın»
        // yalanını yaradardı.
        if (affected == 0)
            throw new InvalidOperationException(
                $"Davamiyyət qeydi yazılmadı (employee={record.EmployeeId}, date={record.WorkDate}) "
                + "— RLS scope uyğunsuzluğu ehtimalı.");
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    internal static string StatusToDb(AttendanceStatus s) => s switch
    {
        AttendanceStatus.NotStarted => "NOT_STARTED",
        AttendanceStatus.PendingVerification => "PENDING_VERIFICATION",
        AttendanceStatus.Verified => "VERIFIED",
        AttendanceStatus.Rejected => "REJECTED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum davamiyyət statusu."),
    };

    internal static AttendanceStatus StatusFromDb(string s) => s switch
    {
        "NOT_STARTED" => AttendanceStatus.NotStarted,
        "PENDING_VERIFICATION" => AttendanceStatus.PendingVerification,
        "VERIFIED" => AttendanceStatus.Verified,
        "REJECTED" => AttendanceStatus.Rejected,
        _ => throw new NotSupportedException($"Naməlum davamiyyət statusu DB-dən gəldi: {s}"),
    };

    private static async Task<IReadOnlyList<AttendanceRecord>> ReadAllAsync(
        NpgsqlCommand cmd, CancellationToken ct)
    {
        var list = new List<AttendanceRecord>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    private static AttendanceRecord Read(NpgsqlDataReader r)
    {
        var rejectReason = r.IsDBNull(9) ? null : r.GetString(9);
        var rejectedAt = r.IsDBNull(10) ? (DateTimeOffset?)null : Utc(r.GetFieldValue<DateTimeOffset>(10));
        var verifiedBy = r.IsDBNull(8) ? (Guid?)null : r.GetGuid(8);

        // `RejectionDetails` operator ID-si tələb edir. Rədd yolunda `verified_by` məhz
        // rədd edən operatoru saxlayır (aqreqat hər iki qərarı eyni sahəyə yazır) —
        // ona görə burada da oradan oxunur.
        RejectionDetails? rejection = rejectReason is not null && rejectedAt is DateTimeOffset ra
            ? new RejectionDetails(verifiedBy ?? Guid.Empty, rejectReason, ra)
            : null;

        return AttendanceRecord.Reconstitute(
            id: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            employeeId: r.GetGuid(2),
            storeId: r.GetGuid(3),
            workDate: r.GetFieldValue<DateOnly>(4),
            status: StatusFromDb(r.GetString(5)),
            requestedAt: r.IsDBNull(6) ? null : Utc(r.GetFieldValue<DateTimeOffset>(6)),
            verifiedAt: r.IsDBNull(7) ? null : Utc(r.GetFieldValue<DateTimeOffset>(7)),
            verifiedBy: verifiedBy,
            rejection: rejection,
            isLate: r.GetBoolean(11),
            lateMinutes: r.GetInt32(12),
            // Tolerantlıq sətrə yazılmır — o, Root parametridir (`LATE_TOLERANCE_MINUTES`)
            // və dəyişəndə köhnə sətirlərə RETROAKTİV tətbiq olunmamalıdır. Bərpada 0
            // qoyulur: qiymətləndirmə artıq aparılıb, nəticə sütunlardadır.
            toleranceMinutes: 0,
            isUnauthorizedAbsence: r.GetBoolean(13),
            ntpVerified: r.GetBoolean(14),
            escalatedAt: r.IsDBNull(15) ? null : Utc(r.GetFieldValue<DateTimeOffset>(15)));
    }

    /// <summary>
    /// Aqreqat <c>Offset == 0</c> tələb edir; Npgsql <c>timestamptz</c>-i sessiyanın
    /// <c>TimeZone</c> parametrinə görə lokal ofsetlə qaytara bilər (an eynidir).
    /// </summary>
    private static DateTimeOffset Utc(DateTimeOffset value) => value.ToUniversalTime();

    private AmbientTenant RequireTenant(string operation)
    {
        var tenant = _ambient.Current;
        if (tenant is null)
            throw new InvalidOperationException(
                $"Davamiyyət əməliyyatı ({operation}) aktiv şirkət kontekstsiz icra edilə bilməz: "
                + _ambient.UnavailableReasonAz);
        return tenant;
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'attendance_records')", conn);
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        _tableExists = exists;
        if (!exists)
        {
            _log.LogError("kompasos.attendance_records cədvəli yoxdur — davamiyyət qeydi aparıla bilmir.");
            throw new NotSupportedException(
                "kompasos.attendance_records cədvəli canlı sxemdə mövcud deyil — Morning Check-in, "
                + "gecikmə qiymətləndirməsi və icazəsiz qayıb təyini onsuz işləyə bilməz.");
        }
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct) =>
        await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
}
