using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.AnnualLeave;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 4 — <see cref="IAnnualLeaveRepository"/>-nin Postgres implementasiyası.
/// İKİ cədvəl: sorğular <c>kompasos.annual_leave_requests</c>, balans
/// <c>kompasos.annual_leave_balances</c>.
/// <para>
/// <b><c>status</c> BURADA enum DEYİL:</b> canlı sxemada <c>annual_leave_requests.status</c>
/// adi <c>text</c> sütunudur (<c>leave_requests.status</c>-dan fərqli olaraq) — ona görə
/// <c>::text</c> cast-ı YOXDUR və yazıda enum cast-ı verilmir.
/// </para>
/// <para>
/// <b>Balans sətri YOXDURSA nə olur:</b> <see cref="ConsumeBalanceAsync"/> <c>false</c>
/// qaytarır (fail-closed) və sətir YARATMIR. Avtomatik 21 günlük sətir açmaq
/// (<see cref="InMemoryAnnualLeaveRepository"/>-nin RAM defoltu) real bazada işçiyə heç
/// kimin təsdiqləmədiyi məzuniyyət hüququ VERƏRDİ — hüquq HR tərəfindən yazılır, repository
/// tərəfindən uydurulmur.
/// </para>
/// </summary>
public sealed class SupabaseAnnualLeaveRepository : TenantScopedRepositoryBase, IAnnualLeaveRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseAnnualLeaveRepository> _log;

    public SupabaseAnnualLeaveRepository(IConfigManager config, ILogger<SupabaseAnnualLeaveRepository> log)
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

    private const string SelectColumns = @"
        SELECT id, tenant_id, employee_id, start_date, end_date, status,
               deducted_days, approved_by, decided_at, decision_note, created_at
        FROM kompasos.annual_leave_requests";

    public async Task<AnnualLeaveRequest?> GetByIdAsync(
        Guid tenantId, Guid requestId, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE id = @id AND (@t::uuid IS NULL OR tenant_id = @t)",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = requestId;
        AddTenant(cmd, scope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadRequest(r) : null;
    }

    /// <summary>
    /// Üst-üstə düşmə şərti: <c>start_date &lt;= @end AND @start &lt;= end_date</c> —
    /// <see cref="InMemoryAnnualLeaveRepository"/> ilə eyni interval kəsişməsi.
    /// </summary>
    public Task<AnnualLeaveRequest?> FindOverlappingApprovedAsync(
        Guid tenantId, Guid employeeId, DateOnly startDate, DateOnly endDate,
        CancellationToken ct = default)
        => FindOverlappingAsync(tenantId, employeeId, startDate, endDate, "APPROVED", ct);

    /// <summary>Eyni kəsişmə, status <c>PENDING_APPROVAL</c> — təkrar sorğunun qarşısı üçün.</summary>
    public Task<AnnualLeaveRequest?> FindOverlappingPendingAsync(
        Guid tenantId, Guid employeeId, DateOnly startDate, DateOnly endDate,
        CancellationToken ct = default)
        => FindOverlappingAsync(tenantId, employeeId, startDate, endDate,
            StatusToDb(AnnualLeaveStatus.PendingApproval), ct);

    // `status` dəyəri parametrdir — iki çağırış yeri sabit sətir ötürür.
    private async Task<AnnualLeaveRequest?> FindOverlappingAsync(
        Guid tenantId, Guid employeeId, DateOnly startDate, DateOnly endDate, string status,
        CancellationToken ct)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + @" WHERE employee_id = @e
                                 AND status = @status
                                 AND start_date <= @end
                                 AND @start <= end_date
                                 AND (@t::uuid IS NULL OR tenant_id = @t)
                               ORDER BY start_date
                               LIMIT 1", session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = status;
        cmd.Parameters.Add("@start", NpgsqlDbType.Date).Value = startDate;
        cmd.Parameters.Add("@end", NpgsqlDbType.Date).Value = endDate;
        AddTenant(cmd, scope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadRequest(r) : null;
    }

    /// <summary>
    /// FAZA 6 / Y-28 — təsdiq gözləyən sorğular, ƏN TƏCİLİ əvvəldə.
    /// <para>
    /// Sıralama <c>start_date</c>-ə görədir, <c>created_at</c>-ə görə yox: HR üçün təcili olan
    /// <b>başlama tarixi yaxınlaşan</b> sorğudur — keçən həftə yazılmış, amma üç ay sonraya
    /// olan sorğu deyil.
    /// </para>
    /// <para>
    /// Bağlantı yoxdursa boş siyahı DEYİL, istisna: «təsdiq gözləyən yoxdur» ilə
    /// «baza qoşulmayıb» tamamilə fərqli hallardır və ikincisi görünməsə HR işçinin
    /// sorğusunu ITIRDİYİNİ bilməz.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<AnnualLeaveRequest>> ListPendingAsync(
        Guid tenantId, int limit = 200, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — təsdiq gözləyən məzuniyyət sorğuları oxuna bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + @" WHERE status = 'PENDING_APPROVAL'
                                 AND (@t::uuid IS NULL OR tenant_id = @t)
                               ORDER BY start_date, created_at
                               LIMIT @lim", session.Connection);
        AddTenant(cmd, scope);
        cmd.Parameters.Add("@lim", NpgsqlDbType.Integer).Value = Math.Clamp(limit, 1, 1000);

        var rows = new List<AnnualLeaveRequest>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) rows.Add(ReadRequest(r));
        return rows;
    }

    /// <summary>DSN yoxdursa açıq istisna — məzuniyyət qərarının sükutla itməsinə icazə yoxdur.</summary>
    public async Task SaveAsync(AnnualLeaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var scope = Wave3ScopeHelper.ToScope(request.TenantId);
        AssertTenantScope(scope);
        AssertTenantMatch(scope, request.TenantId, "annual_leave.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — illik məzuniyyət sorğusu yazıla bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.annual_leave_requests
                (id, tenant_id, employee_id, start_date, end_date, status,
                 deducted_days, approved_by, decided_at, decision_note,
                 created_at, updated_at)
            VALUES
                (@id, @t, @e, @start, @end, @status,
                 @deducted, @approvedBy, @decidedAt, @note,
                 @createdAt, now())
            ON CONFLICT (id) DO UPDATE SET
                start_date    = EXCLUDED.start_date,
                end_date      = EXCLUDED.end_date,
                status        = EXCLUDED.status,
                deducted_days = EXCLUDED.deducted_days,
                approved_by   = EXCLUDED.approved_by,
                decided_at    = EXCLUDED.decided_at,
                decision_note = EXCLUDED.decision_note,
                updated_at    = now()", session.Connection);

        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = request.Id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = request.TenantId;
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = request.EmployeeId;
        // `end_date` UPDATE siyahısındadır: erkən qayıdış (ReturnEarly) məzuniyyəti QISALDIR.
        cmd.Parameters.Add("@start", NpgsqlDbType.Date).Value = request.StartDate;
        cmd.Parameters.Add("@end", NpgsqlDbType.Date).Value = request.EndDate;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(request.Status);
        cmd.Parameters.Add("@deducted", NpgsqlDbType.Numeric).Value = (object?)request.DeductedDays ?? DBNull.Value;
        cmd.Parameters.Add("@approvedBy", NpgsqlDbType.Uuid).Value = (object?)request.ApprovedBy ?? DBNull.Value;
        cmd.Parameters.Add("@decidedAt", NpgsqlDbType.TimestampTz).Value = (object?)request.DecidedAt ?? DBNull.Value;
        cmd.Parameters.Add("@note", NpgsqlDbType.Text).Value = (object?)request.DecisionNote ?? DBNull.Value;
        cmd.Parameters.Add("@createdAt", NpgsqlDbType.TimestampTz).Value = request.CreatedAt;

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// ŞƏRTİ KEÇİD — sorğunun statusu gözlənilən dəyərdədirsə qərarı yazır.
    ///
    /// <para>
    /// <c>SaveAsync</c>-dən fərqi: burada <c>ON CONFLICT</c> YOXDUR, predikatlı UPDATE var.
    /// Sətir artıq qərar alıbsa 0 sətir toxunur və çağıran balansı geri qaytarır. Bu, iki
    /// paralel təsdiqin eyni sorğu üzərində HƏR İKİSİNİN gün silməsini bağlayır.
    /// </para>
    /// </summary>
    public async Task<bool> TryMarkDecidedAsync(
        Guid tenantId, AnnualLeaveRequest request,
        AnnualLeaveStatus expectedPreviousStatus, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);
        AssertTenantMatch(scope, request.TenantId, "annual_leave.try_mark_decided");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — illik məzuniyyət qərarı yazıla bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.annual_leave_requests
               SET status        = @status,
                   deducted_days = @deducted,
                   approved_by   = @approvedBy,
                   decided_at    = @decidedAt,
                   decision_note = @note,
                   end_date      = @end,
                   updated_at    = now()
             WHERE id = @id
               AND status = @expected
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);

        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = request.Id;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(request.Status);
        cmd.Parameters.Add("@expected", NpgsqlDbType.Text).Value = StatusToDb(expectedPreviousStatus);
        cmd.Parameters.Add("@deducted", NpgsqlDbType.Numeric).Value = (object?)request.DeductedDays ?? DBNull.Value;
        cmd.Parameters.Add("@approvedBy", NpgsqlDbType.Uuid).Value = (object?)request.ApprovedBy ?? DBNull.Value;
        cmd.Parameters.Add("@decidedAt", NpgsqlDbType.TimestampTz).Value = (object?)request.DecidedAt ?? DBNull.Value;
        cmd.Parameters.Add("@note", NpgsqlDbType.Text).Value = (object?)request.DecisionNote ?? DBNull.Value;
        cmd.Parameters.Add("@end", NpgsqlDbType.Date).Value = request.EndDate;
        AddTenant(cmd, scope);

        var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return affected > 0;
    }

    /// <summary>
    /// ŞƏRTİ UPDATE + rowcount — interfeys sənədinin tələb etdiyi yarış həlli.
    /// <para>
    /// Qalan balans SAXLANILAN sütun DEYİL, törəmədir:
    /// <c>entitled_days + carried_over_days - used_days</c>. Şərt <c>WHERE</c>-də olduğu üçün
    /// yoxlama və çıxma BİR atomik statement-dədir — iki paralel təsdiq eyni balansı
    /// «kifayətdir» deyə bilmir (ikinci UPDATE 0 sətir toxunur → <c>false</c>).
    /// «Əvvəl SELECT, sonra UPDATE» forması məhz bu yarışı açıq qoyardı.
    /// </para>
    /// </summary>
    public async Task<bool> ConsumeBalanceAsync(
        Guid tenantId, Guid employeeId, int year, decimal days, CancellationToken ct = default)
    {
        if (days <= 0m) return true;   // sıfır/mənfi çıxım — DB-yə toxunmağa ehtiyac yoxdur.

        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — məzuniyyət balansı azaldıla bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.annual_leave_balances
               SET used_days  = used_days + @d,
                   updated_at = now()
             WHERE employee_id = @e
               AND year        = @y
               AND (@t::uuid IS NULL OR tenant_id = @t)
               AND entitled_days + carried_over_days - used_days >= @d", session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@y", NpgsqlDbType.Smallint).Value = (short)year;
        cmd.Parameters.Add("@d", NpgsqlDbType.Numeric).Value = days;
        AddTenant(cmd, scope);

        var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (affected == 0)
            // İki fərqli səbəb eyni nəticəyə gətirir (balans azdır / balans sətri ümumiyyətlə
            // yoxdur) — hər ikisi fail-closed «yox»dur, amma log ayırd etməyə imkan verir.
            _log.LogWarning(
                "ANNUAL_LEAVE_BALANCE_INSUFFICIENT tenant={Tenant} emp={Emp} year={Year} days={Days} " +
                "— balans çatmır və ya balans sətri yoxdur.",
                tenantId, employeeId, year, days);
        return affected > 0;
    }

    /// <summary>
    /// Balansa gün qaytarır (ləğv / erkən qayıdış). <c>GREATEST(0, …)</c> ilə mənfi
    /// <c>used_days</c>-in qarşısı alınır — ikiqat qaytarma cəhdi balansı şişirtməsin.
    /// </summary>
    /// <summary>
    /// SPEC <c>expire_carryover</c> — istifadə EDİLMƏMİŞ köçürməni sıfırlayır.
    ///
    /// <para>
    /// <c>LEAST(carried_over_days, GREATEST(0, used_days))</c>: köçürmə FIFO ilə əvvəl
    /// xərcləndiyi üçün artıq istifadə olunmuş hissə QORUNUR — onu da silsək, işçinin
    /// götürdüyü məzuniyyət geriyə dönük «icazəsiz» olardı və balans mənfiyə düşərdi.
    /// </para>
    /// <para>
    /// <c>WHERE carried_over_days &gt; GREATEST(0, used_days)</c> şərti metodu İDEMPOTENT
    /// edir: ikinci icra 0 sətir toxunur, yəni gündə bir neçə dəfə işə düşən planlaşdırıcı
    /// balansı təkrar-təkrar dəyişmir.
    /// </para>
    /// </summary>
    public async Task<int> ExpireCarryoverAsync(Guid tenantId, int year, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — köçürmə yandırıla bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.annual_leave_balances
               SET carried_over_days = LEAST(carried_over_days, GREATEST(0, used_days)),
                   updated_at        = now()
             WHERE year = @y
               AND carried_over_days > GREATEST(0, used_days)
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@y", NpgsqlDbType.Smallint).Value = (short)year;
        AddTenant(cmd, scope);

        var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (affected > 0)
            _log.LogInformation(
                "ANNUAL_LEAVE_CARRYOVER_EXPIRED tenant={Tenant} year={Year} rows={Rows}",
                tenantId, year, affected);
        return affected;
    }

    public async Task RestoreBalanceAsync(
        Guid tenantId, Guid employeeId, int year, decimal days, CancellationToken ct = default)
    {
        if (days <= 0m) return;

        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — məzuniyyət balansı qaytarıla bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.annual_leave_balances
               SET used_days  = GREATEST(0, used_days - @d),
                   updated_at = now()
             WHERE employee_id = @e
               AND year        = @y
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@y", NpgsqlDbType.Smallint).Value = (short)year;
        cmd.Parameters.Add("@d", NpgsqlDbType.Numeric).Value = days;
        AddTenant(cmd, scope);

        var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (affected == 0)
            _log.LogWarning(
                "ANNUAL_LEAVE_BALANCE_ROW_MISSING tenant={Tenant} emp={Emp} year={Year} days={Days} " +
                "— qaytarılacaq balans sətri tapılmadı, gün İTİRİLDİ (HR balans sətrini açmalıdır).",
                tenantId, employeeId, year, days);
    }

    /// <summary>
    /// Balans sətrinin OXUNMASI (kiosk «İllik məzuniyyət» kartı). Sətir yoxdursa <c>null</c> —
    /// sinif başlığındakı qərarla eyni: bu adapter uydurma «21 gün» defoltu YARATMIR, çünki
    /// məzuniyyət hüququnu HR yazır, repository yox.
    /// <para>
    /// Bağlantı konfiqurasiya olunmayıbsa <c>null</c> DEYİL, istisna atılır: hər iki hal
    /// <c>null</c> qaytarsaydı UI «HR hüquq yazmayıb» ilə «baza qoşulmayıb» arasında fərq
    /// qoya bilməzdi və istifadəçiyə yanlış səbəb göstərilərdi.
    /// </para>
    /// </summary>
    public async Task<AnnualLeaveBalance?> GetBalanceAsync(
        Guid tenantId, Guid employeeId, int year, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — məzuniyyət balansı oxuna bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT tenant_id, employee_id, year, entitled_days, carried_over_days, used_days
              FROM kompasos.annual_leave_balances
             WHERE employee_id = @e
               AND year        = @y
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@y", NpgsqlDbType.Smallint).Value = (short)year;
        AddTenant(cmd, scope);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        return new AnnualLeaveBalance(
            TenantId: r.GetGuid(0),
            EmployeeId: r.GetGuid(1),
            Year: r.GetInt16(2),
            EntitledDays: r.GetDecimal(3),
            CarriedOverDays: r.GetDecimal(4),
            UsedDays: r.GetDecimal(5));
    }

    /// <summary>
    /// ÇOX İŞÇİNİN balansı BİR sorğuda (<c>= ANY(@ids)</c>).
    ///
    /// <para>
    /// <b>Niyə override edilir.</b> Portun defolt impl-i döngü ilə tək-tək oxuyur —
    /// nəticə eynidir, lakin sətir sayı qədər gediş-gəliş yaradır. Supabase pooler-i
    /// SESSİYA rejimindədir (<c>pool_size = 15</c>, CLAUDE.md §7), yəni «İllik Məzuniyyət
    /// Təsdiqi» ekranının açılışı sətir sayı ilə artan bağlantı tsikli demək idi. QA
    /// düymə auditi (2026-09-22) həmin ekranın «Yenilə» düyməsini <b>6 saniyəyə
    /// sığmayan</b> yeganə düymə kimi ölçdü.
    /// </para>
    ///
    /// <para>
    /// Boş massiv üçün sorğu ÜMUMİYYƏTLƏ göndərilmir — <c>= ANY('{}')</c> heç nə
    /// qaytarmayacaq sorğu üçün bağlantı tutmağın mənası yoxdur.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, AnnualLeaveBalance>> ListBalancesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> employeeIds, int year,
        CancellationToken ct = default)
    {
        var map = new Dictionary<Guid, AnnualLeaveBalance>();
        if (employeeIds is null || employeeIds.Count == 0) return map;

        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — məzuniyyət balansları oxuna bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT tenant_id, employee_id, year, entitled_days, carried_over_days, used_days
              FROM kompasos.annual_leave_balances
             WHERE employee_id = ANY(@ids)
               AND year        = @y
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);

        cmd.Parameters.Add("@ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value = employeeIds.ToArray();
        cmd.Parameters.Add("@y", NpgsqlDbType.Smallint).Value = (short)year;
        AddTenant(cmd, scope);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var balance = new AnnualLeaveBalance(
                TenantId: r.GetGuid(0),
                EmployeeId: r.GetGuid(1),
                Year: r.GetInt16(2),
                EntitledDays: r.GetDecimal(3),
                CarriedOverDays: r.GetDecimal(4),
                UsedDays: r.GetDecimal(5));

            map[balance.EmployeeId] = balance;
        }

        return map;
    }

    /// <summary>
    /// FAZA 6 — balans sətrini AÇIR. <c>ON CONFLICT DO NOTHING</c>:
    /// <c>UNIQUE (tenant_id, employee_id, year)</c> üzrə təkrar içra heç nə dəyişmir.
    /// <para>
    /// <b><c>DO UPDATE</c> QƏSDƏN SEÇİLMƏDİ:</b> HR sətri əl ilə düzəldibsə (məs. müqavilə
    /// ilə əlavə gün verib), avtomatik proses onun düzəlişini üstündən yazardı. Üstəlik
    /// təkrar içra köçürməni İKİ DƏFƏ əlavə edərdi.
    /// </para>
    /// </summary>
    public async Task<bool> ProvisionBalanceAsync(
        Guid tenantId, Guid employeeId, int year,
        decimal entitledDays, decimal carriedOverDays, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — illik balans sətri açıla bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.annual_leave_balances
                (tenant_id, employee_id, year, entitled_days, carried_over_days, used_days)
            VALUES (@t, @e, @y, @entitled, @carried, 0)
            ON CONFLICT (tenant_id, employee_id, year) DO NOTHING", session.Connection);

        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@y", NpgsqlDbType.Smallint).Value = (short)year;
        cmd.Parameters.Add("@entitled", NpgsqlDbType.Numeric).Value = entitledDays;
        cmd.Parameters.Add("@carried", NpgsqlDbType.Numeric).Value = carriedOverDays;

        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    /// <summary>
    /// Verilmiş il üçün balans sətri olmayan aktiv işçilər (süzgəc SQL-dədir).
    /// </summary>
    public async Task<IReadOnlyList<(Guid EmployeeId, DateOnly? HireDate)>> ListEmployeesMissingBalanceAsync(
        Guid tenantId, int year, int limit = 500, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — balanssiz işçilər oxuna bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT e.id, e.hire_date
              FROM kompasos.employees e
             WHERE e.is_active = TRUE
               AND (@t::uuid IS NULL OR e.tenant_id = @t)
               AND NOT EXISTS (
                     SELECT 1 FROM kompasos.annual_leave_balances b
                      WHERE b.employee_id = e.id
                        AND b.year = @y
                        AND (@t::uuid IS NULL OR b.tenant_id = @t))
             ORDER BY e.hire_date NULLS LAST, e.id
             LIMIT @lim", session.Connection);

        AddTenant(cmd, scope);
        cmd.Parameters.Add("@y", NpgsqlDbType.Smallint).Value = (short)year;
        cmd.Parameters.Add("@lim", NpgsqlDbType.Integer).Value = Math.Clamp(limit, 1, 2000);

        var rows = new List<(Guid, DateOnly?)>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            rows.Add((r.GetGuid(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateOnly>(1)));
        return rows;
    }

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;

    private static AnnualLeaveRequest ReadRequest(NpgsqlDataReader r) =>
        AnnualLeaveRequest.Reconstitute(
            requestId: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            employeeId: r.GetGuid(2),
            startDate: r.GetFieldValue<DateOnly>(3),
            endDate: r.GetFieldValue<DateOnly>(4),
            createdAt: r.GetFieldValue<DateTimeOffset>(10).ToUniversalTime(),
            status: StatusFromDb(r.GetString(5)),
            deductedDays: r.IsDBNull(6) ? null : r.GetDecimal(6),
            approvedBy: r.IsDBNull(7) ? null : r.GetGuid(7),
            decidedAt: r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8).ToUniversalTime(),
            decisionNote: r.IsDBNull(9) ? null : r.GetString(9));

    private static string StatusToDb(AnnualLeaveStatus s) => s switch
    {
        AnnualLeaveStatus.PendingApproval => "PENDING_APPROVAL",
        AnnualLeaveStatus.Approved => "APPROVED",
        AnnualLeaveStatus.Rejected => "REJECTED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum illik məzuniyyət statusu."),
    };

    private static AnnualLeaveStatus StatusFromDb(string s) => s switch
    {
        "PENDING_APPROVAL" => AnnualLeaveStatus.PendingApproval,
        "APPROVED" => AnnualLeaveStatus.Approved,
        "REJECTED" => AnnualLeaveStatus.Rejected,
        _ => throw new NotSupportedException($"Naməlum illik məzuniyyət statusu DB-dən gəldi: {s}"),
    };
}
