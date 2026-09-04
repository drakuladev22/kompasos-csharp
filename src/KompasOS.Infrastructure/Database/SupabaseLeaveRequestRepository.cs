using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 4 — <see cref="ILeaveRequestRepository"/>-nin <c>kompasos.leave_requests</c>
/// üzərində Postgres implementasiyası. Sütun adları CANLI sxemadan götürülüb
/// (<c>schema-snapshot.json</c>), təxmin edilməyib.
/// <para>
/// <b>Niyə yazıldı:</b> əvvəl yalnız <see cref="InMemoryLeaveRequestRepository"/> qeydiyyatdan
/// keçirdi — yəni 3-addımlı icazə axını (cərimə yaradan ƏSAS axın) proqram bağlananda TAM
/// İTİRDİ. CLAUDE.md <c>leave_requests</c>-i açıq şəkildə AUDİT-KRİTİK sayır, RAM saxlama
/// birbaşa pozuntu idi.
/// </para>
/// <para>
/// <b>Domen ↔ sütun uyğunluğu (ADI FƏRQLİ OLANLAR):</b>
/// <c>AllowanceMinutes</c> → <c>requested_minutes</c>, <c>NtpVerified</c> →
/// <c>requested_ntp_verified</c>, <see cref="LeavePenalty"/> → <c>delay_minutes</c> +
/// <c>total_minutes</c>. Cədvəldə <c>elapsed_minutes</c> sütunu YOXDUR, ona görə bərpa
/// zamanı <c>ElapsedMinutes</c> <c>allowance + delay</c> kimi geri hesablanır (düsturun
/// tərsidir: <c>delay = max(0, elapsed - allowance)</c>).
/// </para>
/// <para>
/// <b><c>escalation_resolved_by</c> niyə yazılmır:</b> domen aqreqatında qarşılığı yoxdur
/// (timeout həlli ayrıca UC-dədir) — INSERT/UPDATE siyahısına salınsaydı, mövcud dəyəri
/// hər <c>SaveAsync</c>-də NULL-la əzərdik.
/// </para>
/// </summary>
public sealed class SupabaseLeaveRequestRepository : TenantScopedRepositoryBase, ILeaveRequestRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseLeaveRequestRepository> _log;

    public SupabaseLeaveRequestRepository(IConfigManager config, ILogger<SupabaseLeaveRequestRepository> log)
    {
        _config = config;
        _log = log;
    }

    // Naxış: SupabaseFineRepository ilə EYNİ lazy-source qapısı.
    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    /// <summary><c>status</c> sütunu <c>kompasos.leave_status</c> enum-udur — <c>::text</c>
    /// cast-ı olmadan Npgsql naməlum OID ilə qarşılaşır.
    /// <para>
    /// <b>K-16 — SÜTUN SIRASI DƏYİŞMƏZDİR (0…16).</b> Vaxt düzəlişinin sahələri SONA əlavə
    /// olunur (17…25), çünki <see cref="ReadRequest"/> ORDİNAL-bağlıdır: mövcud sütunları
    /// tərpətmək bütün oxu yollarını sükutla sürüşdürərdi.
    /// </para>
    /// <para>
    /// <b>Niyə <c>LEFT JOIN LATERAL … LIMIT 1</c>:</b> <c>manual_time_overrides</c>
    /// ƏLAVƏ-YALNIZ tarixçədir (hər qərar YENİ sətir yazır — Python
    /// <c>_save_override</c> ilə eyni). Aqreqata YALNIZ ƏN SONUNCU sətir aiddir; JOIN
    /// olmadan sadə <c>JOIN</c> köhnə sətirləri də gətirib bir icazəni bir neçə dəfə
    /// qaytarardı.
    /// </para>
    /// <para>
    /// <b>Alias-lar (<c>ov_</c>):</b> alt-sorğunun <c>status</c> və <c>reason</c> sütunları
    /// <c>leave_requests</c>-in eyni adlı sütunları ilə toqquşur; mövcud WHERE/ORDER BY
    /// ifadələri isə kvalifikasiyasız ad işlədir. Alias olmasaydı, bu dəyişiklik hər sorğunu
    /// «column reference is ambiguous» ilə çökdürərdi.
    /// </para></summary>
    private const string SelectColumnsWithOverride = @"
        SELECT lr.id, lr.tenant_id, lr.employee_id, lr.store_id, lr.leave_type_id,
               lr.requested_time, lr.requested_ntp_verified, lr.return_claimed_time,
               lr.actual_return_time, lr.verified_at, lr.verified_by, lr.status::text,
               lr.requested_minutes, lr.delay_minutes, lr.total_minutes,
               lr.was_manual_override, lr.escalated_at,
               ov.ov_operator_id, ov.ov_system_time, ov.ov_overridden_time, ov.ov_reason,
               ov.ov_delta_minutes, ov.ov_status, ov.ov_approved_by, ov.ov_approved_at,
               ov.ov_rejection_reason
        FROM kompasos.leave_requests lr
        LEFT JOIN LATERAL (
            SELECT m.operator_id      AS ov_operator_id,
                   m.system_time      AS ov_system_time,
                   m.overridden_time  AS ov_overridden_time,
                   m.reason           AS ov_reason,
                   m.delta_minutes    AS ov_delta_minutes,
                   m.status::text     AS ov_status,
                   m.approved_by      AS ov_approved_by,
                   m.approved_at      AS ov_approved_at,
                   m.rejection_reason AS ov_rejection_reason
            FROM kompasos.manual_time_overrides m
            WHERE m.leave_request_id = lr.id
            ORDER BY m.created_at DESC
            LIMIT 1
        ) ov ON TRUE";

    /// <summary>
    /// <c>manual_time_overrides</c> cədvəli olmayan quraşdırma üçün ehtiyat variant: eyni
    /// ORDİNAL sırası, override sütunları isə <c>NULL</c>. Sütunlar siyahıdan ÇIXARILMIR —
    /// <see cref="ReadRequest"/> ordinal-bağlıdır (naxış: <c>SupabaseFineRepository</c>-nin
    /// <c>attendance_record_id</c> probu).
    /// </summary>
    private const string SelectColumnsWithoutOverride = @"
        SELECT lr.id, lr.tenant_id, lr.employee_id, lr.store_id, lr.leave_type_id,
               lr.requested_time, lr.requested_ntp_verified, lr.return_claimed_time,
               lr.actual_return_time, lr.verified_at, lr.verified_by, lr.status::text,
               lr.requested_minutes, lr.delay_minutes, lr.total_minutes,
               lr.was_manual_override, lr.escalated_at,
               NULL::uuid, NULL::timestamptz, NULL::timestamptz, NULL::text,
               NULL::int, NULL::text, NULL::uuid, NULL::timestamptz, NULL::text
        FROM kompasos.leave_requests lr";

    // Sxem probu — nümunə başına bir dəfə. `int` seçilib ki, oxu atomik olsun
    // (`bool?` iki sahəli struct-dır və parçalanmış oxu nəzəri olaraq mümkündür).
    private const int OverrideProbeUnknown = 0;
    private const int OverrideProbePresent = 1;
    private const int OverrideProbeMissing = 2;
    private int _overrideProbe = OverrideProbeUnknown;

    /// <summary>
    /// Sorğu mətnini seçir. Cədvəl yoxdursa BÜTÜN icazə ekranları çökməməlidir — vaxt
    /// düzəlişi olmadan işləməyə davam edir və səbəb log-a düşür (sükutla udulmur).
    /// </summary>
    private async Task<string> SelectColumnsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var cached = System.Threading.Volatile.Read(ref _overrideProbe);
        if (cached == OverrideProbeUnknown)
        {
            await using var probe = new NpgsqlCommand(
                "SELECT to_regclass('kompasos.manual_time_overrides') IS NOT NULL", conn);
            var present = (bool)(await probe.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
            if (!present)
                _log.LogWarning(
                    "LEAVE_OVERRIDE_TABLE_MISSING — kompasos.manual_time_overrides yoxdur; " +
                    "vaxt düzəlişi (dual-control) saxlanmayacaq və təsdiq növbəsində görünməyəcək.");
            cached = present ? OverrideProbePresent : OverrideProbeMissing;
            System.Threading.Volatile.Write(ref _overrideProbe, cached);
        }
        return cached == OverrideProbePresent ? SelectColumnsWithOverride : SelectColumnsWithoutOverride;
    }

    /// <summary>AÇIQ sayılan statuslar — DB-dəki <c>uq_leave_one_open_per_employee</c>
    /// qismən unikal indeksinin predikatı ilə HƏRFƏN eynidir.</summary>
    private const string OpenStatuses =
        "status::text IN ('OUTSIDE', 'PENDING_RETURN_VERIFICATION', 'TIMEOUT_ESCALATED')";

    public async Task<LeaveRequest?> GetOpenForEmployeeAsync(
        Guid tenantId, Guid employeeId, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;   // oxuda boş nəticə normaldır (DSN hələ qurulmayıb).
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        var select = await SelectColumnsAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            select + $@" WHERE employee_id = @e
                           AND {OpenStatuses}
                           AND (@t::uuid IS NULL OR tenant_id = @t)
                         ORDER BY requested_time DESC
                         LIMIT 1", session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        AddTenant(cmd, scope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadRequest(r) : null;
    }

    /// <summary>
    /// <b>SƏTİR KİLİDİ BURADA TUTULA BİLMİR — bu, gizlədilmiş qüsur deyil, interfeys
    /// formasının nəticəsidir.</b> <c>SELECT … FOR UPDATE</c> kilidi yalnız AÇIQ tranzaksiya
    /// bitənə qədər yaşayır; <see cref="ILeaveRequestRepository"/>-də isə oxu və
    /// <see cref="SaveAsync"/> AYRI çağırışlardır və aralarında tranzaksiya daşıyan
    /// unit-of-work yoxdur. <c>FOR UPDATE</c> yazsaydıq, kilid <c>ExecuteReader</c>-in
    /// implicit tranzaksiyası ilə DƏRHAL buraxılardı — yəni «qorunur» görüntüsü verən, amma
    /// heç nə qorumayan kod.
    /// <para>
    /// SEC-003 yarışını FAKTİKİ bağlayan qat DB-dədir: <c>uq_leave_one_open_per_employee</c>
    /// qismən unikal indeksi bir işçi üçün İKİNCİ açıq icazənin yazılmasını struktur olaraq
    /// bloklayır (paralel STEP 1 ikinci <c>SaveAsync</c>-də <c>SqlState 23505</c> alır).
    /// İnterfeys sənədi bu deqradasiyanı açıq şəkildə icazəli sayır.
    /// </para>
    /// </summary>
    public Task<LeaveRequest?> GetOpenForEmployeeForUpdateAsync(
        Guid tenantId, Guid employeeId, CancellationToken ct = default) =>
        GetOpenForEmployeeAsync(tenantId, employeeId, ct);

    public async Task<LeaveRequest?> GetByIdAsync(
        Guid tenantId, Guid leaveRequestId, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        var select = await SelectColumnsAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            select + " WHERE id = @id AND (@t::uuid IS NULL OR tenant_id = @t)",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = leaveRequestId;
        AddTenant(cmd, scope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadRequest(r) : null;
    }

    /// <summary>
    /// Kamera operatorunun 🟡 növbəsi. <paramref name="storeIds"/> boş/null olduqda mağaza
    /// süzgəci TƏTBİQ EDİLMİR (AllStores scope-u) — <see cref="InMemoryLeaveRequestRepository"/>
    /// ilə eyni davranış; mağaza sərhədini çağıran qat <c>StoreScope</c> ilə onsuz da yoxlayır.
    /// </summary>
    public async Task<IReadOnlyList<LeaveRequest>> ListPendingVerificationAsync(
        Guid tenantId, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var list = new List<LeaveRequest>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        // `@stores::uuid[] IS NULL OR store_id = ANY(@stores)` — massiv parametr, string
        // birləşdirmə YOX (dəyişən sayda IN siyahısı üçün yeganə parametrli forma).
        var select = await SelectColumnsAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            select + @" WHERE status::text = 'PENDING_RETURN_VERIFICATION'
                                 AND (@t::uuid IS NULL OR tenant_id = @t)
                                 AND (@stores::uuid[] IS NULL OR store_id = ANY(@stores))
                               ORDER BY requested_time", session.Connection);
        AddTenant(cmd, scope);
        var storeArray = storeIds is { Count: > 0 } ? new List<Guid>(storeIds).ToArray() : null;
        cmd.Parameters.Add("@stores", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value =
            (object?)storeArray ?? DBNull.Value;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(ReadRequest(r));
        return list;
    }

    /// <summary>
    /// Kamera operatorunun TƏSDİQ NÖVBƏSİ — 🟡 <c>PENDING_RETURN_VERIFICATION</c> VƏ
    /// ⚠️ <c>TIMEOUT_ESCALATED</c> sətirlər BİRLİKDƏ.
    ///
    /// <para>
    /// <b>Niyə <see cref="ListPendingVerificationAsync"/>-dan ayrıdır:</b> o, YALNIZ 🟡
    /// qaytarır və semantikasını genişləndirmək mövcud çağıranların davranışını səssizcə
    /// dəyişərdi. Təsdiq ekranında isə ⚠️ sətirlər MÜTLƏQ görünməlidir: domen 45 dəqiqəlik
    /// eskalasiyadan sonra da təsdiqə icazə verir, yəni onları gizlətmək işçini təsdiqlənməmiş
    /// icazə ilə əbədi asılı qoyardı.
    /// </para>
    ///
    /// <para>
    /// <b>Sıralama ən köhnədən:</b> operator növbəni yuxarıdan aşağı işləyir və ən uzun
    /// gözləyən işçi birinci təsdiqlənir. Gecikmə cəriməsi qayıdış vaxtına görə hesablandığı
    /// üçün sıra məbləğə TƏSİR ETMİR — bu, yalnız ədalətli növbə məsələsidir.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<LeaveRequest>> ListAwaitingVerificationAsync(
        Guid tenantId, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var list = new List<LeaveRequest>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        var select = await SelectColumnsAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            select + @" WHERE status::text IN ('PENDING_RETURN_VERIFICATION', 'TIMEOUT_ESCALATED')
                                 AND (@t::uuid IS NULL OR tenant_id = @t)
                                 AND (@stores::uuid[] IS NULL OR store_id = ANY(@stores))
                               ORDER BY requested_time", session.Connection);
        AddTenant(cmd, scope);
        var storeArray = storeIds is { Count: > 0 } ? new List<Guid>(storeIds).ToArray() : null;
        cmd.Parameters.Add("@stores", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value =
            (object?)storeArray ?? DBNull.Value;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(ReadRequest(r));
        return list;
    }

    /// <summary>
    /// <b>FAZA 6 / K-04 — YEKUN VƏZİYYƏT QAPISI (last-write-wins ARADAN QALDIRILDI).</b>
    /// <para>
    /// Əvvəl <c>DO UPDATE</c> ŞƏRTSİZ idi: iki kamera operatoru eyni icazəni eyni anda
    /// təsdiqləyəndə ikinci yazı birincinin <c>verified_by</c>, <c>verified_at</c>,
    /// <c>delay_minutes</c> və <c>total_minutes</c> dəyərlərini SÜKUTLA əvəz edirdi —
    /// yəni cərimənin əsaslandığı fakt izsiz dəyişirdi. CLAUDE.md qırmızı xətti:
    /// «audit-kritik data heç vaxt last-write-wins ilə həll olunmur».
    /// </para>
    /// <para>
    /// <b>Qapının forması:</b> YEKUN statusdakı sətir (<c>VERIFIED</c>, <c>CANCELLED</c>)
    /// üzərinə yazı TƏTBİQ OLUNMUR. Yeganə istisna Saga kompensasiyasıdır
    /// (<c>LeaveRequest.RevertVerification</c>): cərimə yaradıla bilmədikdə təsdiq geri
    /// alınır və sətir 🟡/⚠️ vəziyyətinə qayıdır — həmin yazıda <c>verified_at</c> və
    /// <c>verified_by</c> MÜTLƏQ NULL olur, ona görə qapı onu forma üzrə tanıya bilir və
    /// «ikinci operatorun təsdiqi» ilə qarışdırmır.
    /// </para>
    /// <para>
    /// <b>Niyə əlavə versiya sütunu yoxdur:</b> canlı sxemdə optimist konkurrensiya üçün
    /// nəzərdə tutulmuş sütun yoxdur və bu port DDL yaratmır (CLAUDE.md §7). Status
    /// maşınının ÖZÜ yetərli qapıdır: yekun vəziyyət geri dönməzdir, ona görə «əvvəlki
    /// dəyəri gördümmü» sualı «sətir hələ açıqdırmı» sualına bərabərdir.
    /// </para>
    /// <para>
    /// <b>Dəyişməz sahələr UPDATE siyahısında YOXDUR</b> (<c>requested_time</c>,
    /// <c>requested_ntp_verified</c>, <c>employee_id</c>, <c>store_id</c>): STEP 1-in rəqəmsal
    /// möhürü domen qaydası olaraq dəyişməzdir, yenilənmə siyahısına salınsaydı hər save
    /// onu yenidən yazma imkanı açardı.
    /// </para>
    /// </summary>
    /// <remarks><c>internal</c>: <c>LeaveRequestSaveConflictGateTests</c> sorğunun formasını
    /// kilidləyir. Qapı sətir sabitidir, ona görə testi ondan AYRI yazmaq iki mənbə yaradardı.</remarks>
    internal const string SaveSql = @"
            INSERT INTO kompasos.leave_requests
                (id, tenant_id, employee_id, store_id, leave_type_id,
                 requested_time, requested_ntp_verified, return_claimed_time,
                 actual_return_time, verified_at, verified_by, status,
                 requested_minutes, delay_minutes, total_minutes,
                 was_manual_override, escalated_at, updated_at)
            VALUES
                (@id, @t, @emp, @store, @leaveType,
                 @requestedTime, @ntp, @returnClaimed,
                 @actualReturn, @verifiedAt, @verifiedBy, @status::kompasos.leave_status,
                 @requestedMin, @delayMin, @totalMin,
                 @wasOverride, @escalatedAt, now())
            ON CONFLICT (id) DO UPDATE SET
                leave_type_id       = EXCLUDED.leave_type_id,
                return_claimed_time = EXCLUDED.return_claimed_time,
                actual_return_time  = EXCLUDED.actual_return_time,
                verified_at         = EXCLUDED.verified_at,
                verified_by         = EXCLUDED.verified_by,
                status              = EXCLUDED.status,
                requested_minutes   = EXCLUDED.requested_minutes,
                delay_minutes       = EXCLUDED.delay_minutes,
                total_minutes       = EXCLUDED.total_minutes,
                was_manual_override = EXCLUDED.was_manual_override,
                escalated_at        = EXCLUDED.escalated_at,
                updated_at          = now()
            WHERE
                -- (a) Sətir hələ AÇIQDIR — normal iş axını.
                leave_requests.status::text NOT IN ('VERIFIED', 'CANCELLED')
                -- (b) Saga kompensasiyası: təsdiq geri alınır (verified_* təmizlənir).
                --     `CANCELLED` bura DAXİL DEYİL — ləğv tam geri dönməzdir.
                OR (leave_requests.status::text = 'VERIFIED'
                    AND EXCLUDED.status::text IN ('PENDING_RETURN_VERIFICATION', 'TIMEOUT_ESCALATED')
                    AND EXCLUDED.verified_at IS NULL
                    AND EXCLUDED.verified_by IS NULL)";

    public async Task SaveAsync(LeaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var scope = Wave3ScopeHelper.ToScope(request.TenantId);
        AssertTenantScope(scope);
        AssertTenantMatch(scope, request.TenantId, "leave_request.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — icazə sorğusu yazıla bilmədi " +
                "(leave_requests AUDİT-KRİTİKdir, sükutla atlanmır).");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SaveSql, session.Connection);

        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = request.Id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = request.TenantId;
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = request.EmployeeId;
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = request.StoreId;
        cmd.Parameters.Add("@leaveType", NpgsqlDbType.Uuid).Value = (object?)request.LeaveTypeId ?? DBNull.Value;
        cmd.Parameters.Add("@requestedTime", NpgsqlDbType.TimestampTz).Value = request.RequestedTime;
        cmd.Parameters.Add("@ntp", NpgsqlDbType.Boolean).Value = request.NtpVerified;
        cmd.Parameters.Add("@returnClaimed", NpgsqlDbType.TimestampTz).Value = (object?)request.ReturnClaimedTime ?? DBNull.Value;
        cmd.Parameters.Add("@actualReturn", NpgsqlDbType.TimestampTz).Value = (object?)request.ActualReturnTime ?? DBNull.Value;
        cmd.Parameters.Add("@verifiedAt", NpgsqlDbType.TimestampTz).Value = (object?)request.VerifiedAt ?? DBNull.Value;
        cmd.Parameters.Add("@verifiedBy", NpgsqlDbType.Uuid).Value = (object?)request.VerifiedBy ?? DBNull.Value;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(request.Status);
        cmd.Parameters.Add("@requestedMin", NpgsqlDbType.Integer).Value = request.AllowanceMinutes;
        cmd.Parameters.Add("@delayMin", NpgsqlDbType.Integer).Value = request.Penalty?.DelayMinutes ?? 0;
        cmd.Parameters.Add("@totalMin", NpgsqlDbType.Integer).Value = request.Penalty?.TotalMinutes ?? 0;
        // `Override is not null` — RƏDD EDİLMİŞ override də bayrağı qaldırır: audit sualı
        // «bu sətrə əl gəzdirilibmi?»dir, «düzəliş qüvvəyə mindimi?» deyil.
        cmd.Parameters.Add("@wasOverride", NpgsqlDbType.Boolean).Value = request.Override is not null;
        cmd.Parameters.Add("@escalatedAt", NpgsqlDbType.TimestampTz).Value = (object?)request.EscalatedAt ?? DBNull.Value;

        var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        AssertWriteApplied(affected, request, _log);

        // K-16: vaxt düzəlişinin ÖZÜ ayrı cədvəldədir. Əvvəl bu addım YOX İDİ — yalnız
        // `was_manual_override` bayrağı yazılırdı, yəni gözləyən dual-control sorğusu
        // proqram sətri yenidən oxuyan kimi İTİRDİ və ikinci təsdiq mümkün olmurdu.
        if (request.Override is not null)
            await SaveOverrideAsync(session.Connection, request, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// K-04 — yazının FAKTİKİ tətbiq olunduğunu təsdiqləyir.
    /// <para>
    /// Qapı (<see cref="SaveSql"/>-dəki <c>WHERE</c>) yazını rədd etdikdə
    /// <c>ExecuteNonQuery</c> İSTİSNA ATMIR, sadəcə <c>0</c> qaytarır. Nəticəni
    /// yoxlamasaydıq çağıran «yazıldı» sanardı — yəni qapını qoyub konflikti YENƏ də
    /// sükutla itirərdik (düzəltdiyimiz qüsurun eynisi).
    /// </para>
    /// </summary>
    /// <remarks><c>internal static</c>: bu qərar canlı DB olmadan sınana bilsin
    /// (<c>AuditCriticalWriteConflictExceptionTests</c>) — sınaq üçün istehsalat bazasına
    /// sətir yazmaq variantı istisnadır.</remarks>
    internal static void AssertWriteApplied(
        int affected, LeaveRequest request, ILogger<SupabaseLeaveRequestRepository>? log = null)
    {
        if (affected != 0) return;

        log?.LogCritical(
            "LEAVE_REQUEST_WRITE_CONFLICT — icazə sorğusu artıq yekun vəziyyətdədir; " +
            "yazı tətbiq edilmədi. id={LeaveRequestId} tenant={TenantId} employee={EmployeeId} " +
            "attemptedStatus={AttemptedStatus} verifiedBy={VerifiedBy}",
            request.Id, request.TenantId, request.EmployeeId,
            StatusToDb(request.Status), request.VerifiedBy);

        throw new AuditCriticalWriteConflictException(
            "kompasos.leave_requests", request.Id,
            $"İcazə sorğusu artıq yekun vəziyyətə keçib (təsdiqlənib və ya ləğv edilib) — " +
            $"'{StatusToDb(request.Status)}' yazısı tətbiq edilmədi. Sətri yenidən oxuyub " +
            "əməliyyatı təkrarlayın; başqa operator eyni sorğunu artıq yekunlaşdırıb.");
    }

    /// <summary>
    /// <c>manual_time_overrides</c> — ƏLAVƏ-YALNIZ tarixçə (Python <c>_save_override</c>
    /// köçürməsi). Hər qərar YENİ sətir yazır, oxu isə ən sonuncunu götürür: audit sualı
    /// «bu vaxt hansı addımlardan keçdi?»dir və üzərinə yazsaydıq cavab itərdi.
    /// <para>
    /// <b>Status xəritəsi:</b> <c>REJECTED</c> HƏM insan rəddini, HƏM timeout ləğvini bildirir
    /// (M-5) — fərq <c>approved_by</c>-ın boşluğunda və <c>rejection_reason</c> mətnindədir.
    /// <c>override_status</c> enum-una beşinci dəyər əlavə etmək bu portun səlahiyyətində
    /// deyil (C# tərəf DDL yaratmır, CLAUDE.md §7) və onsuz da lazım deyil.
    /// </para>
    /// <para>
    /// <b>İstisna SÜKUTLA UDULMUR:</b> yazılmayan düzəliş yuxarı atılır ki, çağıran qat
    /// operatora «düzəliş qeydə alınmadı» desin — əks halda operator düzəlişin qüvvəyə
    /// mindiyini sanardı və ikinci təsdiq heç vaxt gəlməzdi.
    /// </para>
    /// </summary>
    private static async Task SaveOverrideAsync(
        NpgsqlConnection conn, LeaveRequest request, CancellationToken ct)
    {
        var over = request.Override!;
        var status =
            over.IsRejected ? "REJECTED"
            : over.IsPendingApproval ? "PENDING_DUAL_CONTROL"
            : over.ApprovedBy is not null ? "APPROVED"
            : "AUTO_APPROVED";

        // `approved_by` = «İKİNCİ ŞƏXSİN kimliyi»: təsdiqdə təsdiqləyən, rəddə rədd edən.
        // `REJECTED` + NULL = qərarı insan vermədi (timeout). `chk_override_dual_control`
        // yalnız `APPROVED` üçün doluluq tələb edir, ona görə bu istifadə sxemə uyğundur.
        var decidedBy = over.IsRejected ? over.RejectedBy : over.ApprovedBy;
        var decidedAt = over.IsRejected ? over.RejectedAt : over.ApprovedAt;

        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.manual_time_overrides
                (tenant_id, leave_request_id, operator_id, employee_id,
                 system_time, overridden_time, delta_minutes, reason,
                 status, approved_by, approved_at, rejection_reason)
            VALUES
                (@t, @leave, @op, @emp,
                 @systemTime, @overriddenTime, @delta, @reason,
                 @status::kompasos.override_status, @approvedBy, @approvedAt, @rejectionReason)", conn);

        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = request.TenantId;
        cmd.Parameters.Add("@leave", NpgsqlDbType.Uuid).Value = request.Id;
        cmd.Parameters.Add("@op", NpgsqlDbType.Uuid).Value = over.OperatorId;
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = request.EmployeeId;
        cmd.Parameters.Add("@systemTime", NpgsqlDbType.TimestampTz).Value = over.SystemTime;
        cmd.Parameters.Add("@overriddenTime", NpgsqlDbType.TimestampTz).Value = over.OverriddenTime;
        cmd.Parameters.Add("@delta", NpgsqlDbType.Integer).Value = over.DeltaMinutes;
        cmd.Parameters.Add("@reason", NpgsqlDbType.Text).Value = over.Reason;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = status;
        cmd.Parameters.Add("@approvedBy", NpgsqlDbType.Uuid).Value = (object?)decidedBy ?? DBNull.Value;
        cmd.Parameters.Add("@approvedAt", NpgsqlDbType.TimestampTz).Value = (object?)decidedAt ?? DBNull.Value;
        cmd.Parameters.Add("@rejectionReason", NpgsqlDbType.Text).Value =
            (object?)over.RejectionReason ?? DBNull.Value;

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        // Root scope (vendor cross-tenant oxu) halında NULL göndərilir və planlaşdırıcı
        // `@t::uuid IS NULL` qolunda süzgəci atır — SupabaseFineRepository ilə eyni naxış.
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;

    private static LeaveRequest ReadRequest(NpgsqlDataReader r)
    {
        var status = StatusFromDb(r.GetString(11));
        var allowance = r.GetInt32(12);
        var delay = r.GetInt32(13);
        var total = r.GetInt32(14);

        // Cəza YALNIZ təsdiqlənmiş sətir üçün mənalıdır — açıq sətirdə delay/total sütunları
        // DB defoltu (0) ilə durur və `LeavePenalty` yaratmaq «cərimə hesablanıb» yanılması verərdi.
        LeavePenalty? penalty = status == LeaveStatus.Verified
            ? new LeavePenalty(
                ElapsedMinutes: allowance + delay,   // düsturun tərsi: delay = max(0, elapsed - allowance)
                AllowanceMinutes: allowance,
                DelayMinutes: delay,
                TotalMinutes: total)
            : null;

        return LeaveRequest.Reconstitute(
            id: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            employeeId: r.GetGuid(2),
            storeId: r.GetGuid(3),
            requestedTime: r.GetFieldValue<DateTimeOffset>(5).ToUniversalTime(),
            leaveTypeId: r.IsDBNull(4) ? null : r.GetGuid(4),
            allowanceMinutes: allowance,
            ntpVerified: r.GetBoolean(6),
            status: status,
            returnClaimedTime: r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7).ToUniversalTime(),
            actualReturnTime: r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8).ToUniversalTime(),
            verifiedAt: r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9).ToUniversalTime(),
            verifiedBy: r.IsDBNull(10) ? null : r.GetGuid(10),
            escalatedAt: r.IsDBNull(16) ? null : r.GetFieldValue<DateTimeOffset>(16).ToUniversalTime(),
            penalty: penalty,
            manualOverride: ReadOverride(r));
    }

    /// <summary>
    /// K-16 — <c>manual_time_overrides</c>-in ƏN SONUNCU sətri (ordinal 17…25).
    /// <para>
    /// <b>Niyə <c>RequiresDualControl</c> sütundan oxunmur:</b> cədvəldə belə sütun YOXDUR —
    /// tələb <c>status</c>-dan törəyir (<c>PENDING_DUAL_CONTROL</c> = tələb var və hələ
    /// qərar yoxdur; <c>APPROVED</c> = tələb var idi və ikinci şəxs təsdiqlədi).
    /// <c>AUTO_APPROVED</c> həddin altındakı düzəlişdir və ikinci təsdiq tələb ETMİR.
    /// </para>
    /// <para>
    /// <b><c>REJECTED</c> + boş <c>approved_by</c> = qərarı İNSAN vermədi</b> (timeout, M-5).
    /// Python <c>_save_override</c> ilə eyni oxunuş: <c>approved_by</c> sütunu «ikinci şəxsin
    /// kimliyi» mənasını daşıyır — təsdiqdə təsdiqləyən, rəddə rədd edən.
    /// </para>
    /// </summary>
    private static ManualOverride? ReadOverride(NpgsqlDataReader r)
    {
        if (r.IsDBNull(17) || r.IsDBNull(22)) return null;   // operator_id / status boşdursa sətir yoxdur

        var dbStatus = r.GetString(22);
        var decidedBy = r.IsDBNull(23) ? (Guid?)null : r.GetGuid(23);
        var decidedAt = r.IsDBNull(24) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(24).ToUniversalTime();
        var rejectionReason = r.IsDBNull(25) ? null : r.GetString(25);

        var isRejected = string.Equals(dbStatus, "REJECTED", StringComparison.Ordinal);
        var requiresDualControl = dbStatus is "PENDING_DUAL_CONTROL" or "APPROVED"
            // Rədd edilmiş sətir də dual-control tələbindən doğulub — `AUTO_APPROVED`
            // heç vaxt rədd edilmir (qərar mərhələsi yoxdur).
            || isRejected;

        return ManualOverride.Reconstitute(
            operatorId: r.GetGuid(17),
            systemTime: r.GetFieldValue<DateTimeOffset>(18).ToUniversalTime(),
            overriddenTime: r.GetFieldValue<DateTimeOffset>(19).ToUniversalTime(),
            reason: r.GetString(20),
            deltaMinutes: r.GetInt32(21),
            requiresDualControl: requiresDualControl,
            approvedBy: isRejected ? null : decidedBy,
            approvedAt: isRejected ? null : decidedAt,
            rejectedBy: isRejected ? decidedBy : null,
            rejectedAt: isRejected ? decidedAt : null,
            rejectionReason: isRejected ? rejectionReason : null);
    }

    private static string StatusToDb(LeaveStatus s) => s switch
    {
        LeaveStatus.Outside => "OUTSIDE",
        LeaveStatus.PendingReturnVerification => "PENDING_RETURN_VERIFICATION",
        LeaveStatus.Verified => "VERIFIED",
        LeaveStatus.TimeoutEscalated => "TIMEOUT_ESCALATED",
        LeaveStatus.Cancelled => "CANCELLED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum icazə statusu."),
    };

    private static LeaveStatus StatusFromDb(string s) => s switch
    {
        "OUTSIDE" => LeaveStatus.Outside,
        "PENDING_RETURN_VERIFICATION" => LeaveStatus.PendingReturnVerification,
        "VERIFIED" => LeaveStatus.Verified,
        "TIMEOUT_ESCALATED" => LeaveStatus.TimeoutEscalated,
        "CANCELLED" => LeaveStatus.Cancelled,
        _ => throw new NotSupportedException($"Naməlum icazə statusu DB-dən gəldi: {s}"),
    };
}
