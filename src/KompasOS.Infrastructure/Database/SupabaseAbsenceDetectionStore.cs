using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;   // TenantScopedRepositoryBase
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC <c>detect_absences</c> portunun Postgres tərəfi.
///
/// <para>
/// <b>Namizədlərin mənbəyi <c>shift_assignments</c>-dir, <c>attendance_records</c> yox.</b>
/// Heç gəlməyən işçinin davamiyyət sətri ÜMUMİYYƏTLƏ yoxdur (yeganə INSERT yolu kioskdakı
/// check-in-dir), ona görə mövcud <c>ListExpectedOnAsync</c> ən ağır halı görmürdü.
/// </para>
/// <para>
/// <b>Gün sərhədi MAĞAZANIN qurşağında hesablanır</b> (<c>stores.timezone</c>): UTC gecə
/// yarısı ilə işləsək, UTC+4 mağazada gün hələ bitməmiş 4 saat qabaq «qayıb» yazılardı.
/// Hesablamanı Postgres edir — bir tenant-ın mağazaları müxtəlif qurşaqlarda ola bilər,
/// yəni tək bir «bugün» tarixi seçmək səhv olardı.
/// </para>
/// </summary>
public sealed class SupabaseAbsenceDetectionStore : TenantScopedRepositoryBase, IAbsenceDetectionStore
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseAbsenceDetectionStore> _log;

    public SupabaseAbsenceDetectionStore(
        IConfigManager config, ILogger<SupabaseAbsenceDetectionStore> log)
    {
        _config = config;
        _log = log;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct) =>
        await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);

    /// <summary>
    /// <c>@now</c> parametr kimi verilir, <c>now()</c> DEYİL: vaxtın YEGANƏ mənbəyi
    /// <c>IServerClock</c>-dur (TIME-1) və test determinist qalmalıdır.
    /// </summary>
    internal const string SelectCandidatesSql = @"
        SELECT sa.employee_id,
               e.store_id,
               sa.shift_date,
               ar.id                                      AS record_id,
               COALESCE(ar.check_in_status::text, 'NOT_STARTED') AS status
          FROM kompasos.shift_assignments sa
          JOIN kompasos.employees e ON e.id = sa.employee_id
          JOIN kompasos.stores    s ON s.id = e.store_id
          LEFT JOIN kompasos.attendance_records ar
                 ON ar.employee_id = sa.employee_id
                AND ar.work_date   = sa.shift_date
         WHERE sa.is_off_day = FALSE
           AND e.is_active   = TRUE
           AND (@t::uuid IS NULL OR sa.tenant_id = @t)
           -- Günü BİTMİŞ olmalıdır (mağazanın öz təqvimində).
           AND sa.shift_date <  (@now AT TIME ZONE s.timezone)::date
           AND sa.shift_date >= (@now AT TIME ZONE s.timezone)::date - @lookback
           -- Təsdiqlənmiş gəliş qayıb deyil; artıq işarələnmiş sətir təkrar işlənmir.
           AND (ar.id IS NULL
                OR (ar.check_in_status <> 'VERIFIED'::kompasos.check_in_status
                    AND ar.is_unauthorized_absence = FALSE))
         ORDER BY sa.shift_date, e.store_id, sa.employee_id";

    /// <summary>
    /// Şərti UPSERT — bayraq yalnız hələ təsdiqlənməmiş və hələ işarələnməmiş sətrə yazılır.
    /// <c>rowcount = 0</c> «başqa tur qabaqladı» deməkdir və çağıran hadisəni YAYMIR.
    /// </summary>
    internal const string MarkAbsenceSql = @"
        INSERT INTO kompasos.attendance_records
            (id, tenant_id, employee_id, store_id, work_date,
             check_in_status, is_unauthorized_absence, updated_at)
        SELECT gen_random_uuid(), e.tenant_id, e.id, e.store_id, @workDate,
               'NOT_STARTED'::kompasos.check_in_status, TRUE, now()
          FROM kompasos.employees e
         WHERE e.id = @e
           AND (@t::uuid IS NULL OR e.tenant_id = @t)
        ON CONFLICT (employee_id, work_date) DO UPDATE SET
            is_unauthorized_absence = TRUE,
            updated_at              = now()
        WHERE kompasos.attendance_records.check_in_status
              <> 'VERIFIED'::kompasos.check_in_status
          AND kompasos.attendance_records.is_unauthorized_absence = FALSE";

    public async Task<IReadOnlyList<AbsenceCandidate>> ListCandidatesAsync(
        TenantScope tenantScope, DateTimeOffset now, int lookbackDays, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return Array.Empty<AbsenceCandidate>();

        // Mənfi/sıfır pəncərə sorğunu mənasız edərdi (heç bir gün seçilməzdi) — sükutla
        // boş nəticə qaytarmaqdansa ən azı bir gün baxılır.
        var lookback = lookbackDays > 0 ? lookbackDays : 1;

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SelectCandidatesSql, session.Connection);
        AddTenant(cmd, tenantScope);
        cmd.Parameters.Add("@now", NpgsqlDbType.TimestampTz).Value = now;
        cmd.Parameters.Add("@lookback", NpgsqlDbType.Integer).Value = lookback;

        var list = new List<AbsenceCandidate>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new AbsenceCandidate(
                EmployeeId: r.GetGuid(0),
                StoreId: r.GetGuid(1),
                WorkDate: DateOnly.FromDateTime(r.GetDateTime(2)),
                RecordId: r.IsDBNull(3) ? null : r.GetGuid(3),
                Status: ParseStatus(r.GetString(4))));
        }
        return list;
    }

    public async Task<bool> MarkAbsenceAsync(
        TenantScope tenantScope, AbsenceCandidate candidate, DateTimeOffset detectedAt,
        CancellationToken ct = default)
    {
        if (candidate is null) throw new ArgumentNullException(nameof(candidate));
        AssertTenantScope(tenantScope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — icazəsiz qayıb yazıla bilmədi.");

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(MarkAbsenceSql, session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = candidate.EmployeeId;
        cmd.Parameters.Add("@workDate", NpgsqlDbType.Date).Value = candidate.WorkDate;
        AddTenant(cmd, tenantScope);

        var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (affected == 0)
            _log.LogDebug(
                "ABSENCE_MARK_SKIPPED emp={Emp} date={Date} — sətir artıq təsdiqlənib və ya işarələnib.",
                candidate.EmployeeId, candidate.WorkDate);
        return affected > 0;
    }

    /// <summary>
    /// Root scope-da tenant süzgəci NULL olur (bütün kirayəçilər) — digər repozitoriyalarla
    /// eyni naxış.
    /// </summary>
    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;

    /// <summary>
    /// DB enum mətnini domen statusuna çevirir. Naməlum dəyər <c>NotStarted</c>-a düşür:
    /// bu, aqreqatın «qayıb ola bilər» qolunu açıq saxlayır və şərti SQL onsuz da
    /// təsdiqlənmiş sətri yazmır.
    /// </summary>
    private static AttendanceStatus ParseStatus(string raw) => raw switch
    {
        "PENDING_VERIFICATION" => AttendanceStatus.PendingVerification,
        "VERIFIED" => AttendanceStatus.Verified,
        "REJECTED" => AttendanceStatus.Rejected,
        _ => AttendanceStatus.NotStarted,
    };
}
