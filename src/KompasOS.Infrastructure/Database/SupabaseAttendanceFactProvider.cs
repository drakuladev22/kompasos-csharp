using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 3 — tabelin ön-doldurma faktlarını canlı bazadan yığır.
///
/// <para>
/// <b>Statusu BURADA hesablamırıq.</b> Provayder yalnız XAM faktları qaytarır
/// (gəldi/gecikdi/planlı istirahət/məzuniyyət); <c>VERIFIED</c>, <c>ABSENT</c>,
/// <c>UNPLANNED</c> qərarını <see cref="AttendanceFact.DeriveStatus"/> verir — yəni
/// DOMEN. Əks halda eyni prioritet qaydası (məsələn «məzuniyyət check-in siqnalından
/// üstündür») həm SQL-də, həm C#-da təkrarlanardı və biri dəyişəndə digəri sükutla
/// köhnə qalardı.
/// </para>
///
/// <para>
/// <b>Siyahının mənbəyi işçi reyestridir, davamiyyət cədvəli DEYİL.</b> Sorğu
/// <c>employees</c>-dən başlayıb <c>attendance_records</c>-a LEFT JOIN edir: qeydi
/// ÜMUMİYYƏTLƏ olmayan işçi məhz tabelin tapmalı olduğu haldır (qayıb). Əgər sorğu
/// davamiyyət cədvəlindən başlasaydı, işə gəlməyən adam tabeldə heç görünməzdi.
/// </para>
/// </summary>
public sealed class SupabaseAttendanceFactProvider : TenantScopedRepositoryBase, IAttendanceFactProvider
{
    private readonly IConfigManager _config;
    private readonly IServerClock _clock;
    private readonly ILogger<SupabaseAttendanceFactProvider> _log;

    public SupabaseAttendanceFactProvider(
        IConfigManager config, IServerClock clock, ILogger<SupabaseAttendanceFactProvider> log)
    {
        _config = config;
        _clock = clock;
        _log = log;
    }

    /// <summary>
    /// Bir mağazanın bir gününə aid xam faktlar.
    ///
    /// <para>
    /// <b>Tarix müqayisələri mağazanın saat qurşağındadır</b> (<c>stores.timezone</c>,
    /// defolt <c>Asia/Baku</c>) — UTC-yə görə hesablansaydı, axşam saat 20:00-dan sonrakı
    /// icazə sabahkı günə düşərdi və işçi «icazəsiz qayıb» kimi görünərdi.
    /// </para>
    /// </summary>
    internal const string FactsSql = @"
        SELECT e.id,
               COALESCE(sa.is_off_day, false)                                   AS planned_off,
               COALESCE(a.check_in_status::text = 'VERIFIED', false)             AS has_verified,
               COALESCE(a.check_in_status::text = 'PENDING_VERIFICATION', false) AS is_pending,
               COALESCE(a.is_late, false)                                        AS is_late,
               COALESCE(a.late_minutes, 0)                                       AS late_minutes,
               EXISTS (SELECT 1
                         FROM kompasos.annual_leave_requests alr
                        WHERE alr.employee_id = e.id
                          AND alr.status = 'APPROVED'
                          AND @sheetDate BETWEEN alr.start_date AND alr.end_date) AS on_annual_leave,
               EXISTS (SELECT 1
                         FROM kompasos.leave_requests lr
                        WHERE lr.employee_id = e.id
                          AND lr.status::text = 'OUTSIDE'
                          AND (lr.requested_time AT TIME ZONE st.timezone)::date = @sheetDate)
                                                                                 AS is_outside
          FROM kompasos.employees e
          JOIN kompasos.stores st            ON st.id = e.store_id
          LEFT JOIN kompasos.attendance_records a
                 ON a.employee_id = e.id AND a.work_date = @sheetDate
          LEFT JOIN kompasos.shift_assignments sa
                 ON sa.employee_id = e.id AND sa.shift_date = @sheetDate
         WHERE e.store_id = @storeId
           AND e.is_active = true
         ORDER BY e.first_name, e.last_name";

    /// <summary>Mağazanın saat qurşağında hazırkı tarix — «gün bitibmi» sualı üçün.</summary>
    private const string StoreTodaySql = @"
        SELECT (@now AT TIME ZONE st.timezone)::date
          FROM kompasos.stores st
         WHERE st.id = @storeId";

    public async Task<IReadOnlyList<AttendanceFact>> FactsForAsync(
        TenantScope tenantScope, Guid storeId, DateOnly sheetDate, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        // Fail-loud: boş siyahı qaytarmaq «bu mağazada işçi yoxdur» kimi oxunardı və
        // menecer BOŞ tabeli təsdiqləməyə çalışardı (aqreqat onu rədd edir, amma səbəbi
        // görünməzdi).
        var src = await GetSourceAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — tabel faktları oxuna bilmir.");

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);

        var (serverNow, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var dayIsOver = await ResolveDayIsOverAsync(
            session.Connection, storeId, sheetDate, serverNow, ct).ConfigureAwait(false);

        var facts = new List<AttendanceFact>();
        await using var cmd = new NpgsqlCommand(FactsSql, session.Connection);
        cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = storeId;
        cmd.Parameters.Add("@sheetDate", NpgsqlDbType.Date).Value = sheetDate;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);

        // ⚠️ OXU ORDİNALLA DEYİL, ADLA APARILIR.
        //
        // BUG: əvvəl `IsCurrentlyOutside: r.GetBoolean(8)` yazılmışdı, halbuki `FactsSql`
        // cəmi SƏKKİZ sütun qaytarır (0..7) və `is_outside` YEDDİNCİDİR. Nəticə: ilk sətir
        // oxunan kimi `IndexOutOfRangeException` — «Gündəlik Tabel» ekranı HƏR açılışda
        // çökürdü. `OpenAsync` bütün axının girişi olduğuna görə Mağaza Menecerinin
        // gündəlik işi (qeyd, təsdiq, yenidən açma) tamamilə ölü idi.
        //
        // Testlər tutmurdu: onlar `FakeFactProvider` işlədir və SQL-i yalnız sətir-fraqment
        // kimi yoxlayır — ordinal sürüşməsi belə testlə PRİNSİPCƏ görünmür.
        //
        // Ada görə oxu eyni sinif səhvi gələcəkdə də bağlayır: SELECT siyahısına sütun
        // əlavə/silinəndə ordinallar sürüşür, adlar isə sabit qalır (hamısı `AS` ilə
        // FactsSql-in özündə təyin olunub, dinamik SQL yoxdur).
        var oEmployee = r.GetOrdinal("id");
        var oPlannedOff = r.GetOrdinal("planned_off");
        var oHasVerified = r.GetOrdinal("has_verified");
        var oIsPending = r.GetOrdinal("is_pending");
        var oIsLate = r.GetOrdinal("is_late");
        var oLateMinutes = r.GetOrdinal("late_minutes");
        var oOnAnnualLeave = r.GetOrdinal("on_annual_leave");
        var oIsOutside = r.GetOrdinal("is_outside");

        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            facts.Add(new AttendanceFact(
                EmployeeId: r.GetGuid(oEmployee),
                PlannedOff: r.GetBoolean(oPlannedOff),
                HasVerifiedCheckIn: r.GetBoolean(oHasVerified),
                IsPendingVerification: r.GetBoolean(oIsPending),
                IsCurrentlyOutside: r.GetBoolean(oIsOutside),
                IsLate: r.GetBoolean(oIsLate),
                LateMinutes: r.GetInt32(oLateMinutes),
                DayIsOver: dayIsOver,
                OnAnnualLeave: r.GetBoolean(oOnAnnualLeave)));
        }

        _log.LogInformation(
            "ATTENDANCE_FACTS store={Store} date={Date} employees={Count} dayIsOver={Over}",
            storeId, sheetDate, facts.Count, dayIsOver);
        return facts;
    }

    /// <summary>
    /// «Gün bitdimi» — <see cref="AttendanceFact.DayIsOver"/> üçün. Qərar SERVER saatına
    /// və MAĞAZANIN qurşağına görə verilir: iş masasının saatı yanlış qurulubsa, hələ
    /// davam edən gün «bitmiş» sayılıb bütün gəlməmişləri qayıb elan edərdi.
    /// </summary>
    private static async Task<bool> ResolveDayIsOverAsync(
        NpgsqlConnection connection, Guid storeId, DateOnly sheetDate,
        DateTimeOffset serverNow, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(StoreTodaySql, connection);
        cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = storeId;
        cmd.Parameters.Add("@now", NpgsqlDbType.TimestampTz).Value = serverNow.ToUniversalTime();

        var scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (scalar is not DateTime storeToday)
        {
            // Mağaza sətri tapılmadı — UTC-yə düşürük. Bu, ən pis halda gün sonunda
            // bir neçə saatlıq fərq deməkdir; sükutla `true` qaytarmaqdan təhlükəsizdir.
            return sheetDate < DateOnly.FromDateTime(serverNow.UtcDateTime);
        }
        return sheetDate < DateOnly.FromDateTime(storeToday);
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
            {
                _log.LogWarning("Postgres DSN yoxdur — tabel fakt provayderi işləmir.");
                return null;
            }
        return src;
    }
}
