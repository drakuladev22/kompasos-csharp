using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Shifts;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Shifts;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 3 — Interactive Shift Matrix (<see cref="IShiftPlanningRepository"/>) →
/// <c>kompasos.shift_assignments</c>.
/// <para>
/// <b>Mağaza süzgəci JOIN ilədir, sütun ilə DEYİL:</b> <c>shift_assignments</c>-də
/// <c>store_id</c> YOXDUR (təyinat işçiyə bağlıdır) — <see cref="ListRangeAsync"/> mağazanı
/// <c>employees</c>-dən oxuyur. <see cref="InMemoryShiftPlanningRepository"/>-dəki
/// <c>SeedEmployeeStore</c> məhz bu JOIN-in RAM əvəzidir.
/// </para>
/// <para>
/// <b><c>source</c> enum DEYİL:</b> canlı sxemada adi <c>text</c> sütunudur
/// (defolt <c>'ADMIN_MATRIX'</c>), ona görə cast verilmir.
/// </para>
/// </summary>
public sealed class SupabaseShiftPlanningRepository : TenantScopedRepositoryBase, IShiftPlanningRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseShiftPlanningRepository> _log;

    public SupabaseShiftPlanningRepository(IConfigManager config, ILogger<SupabaseShiftPlanningRepository> log)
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
        SELECT sa.id, sa.tenant_id, sa.employee_id, sa.shift_date,
               sa.is_off_day, sa.work_mode_id, sa.assigned_by, sa.source
        FROM kompasos.shift_assignments sa";

    public async Task<ShiftAssignment?> GetAssignmentAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly shiftDate, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + @" WHERE sa.employee_id = @e
                                 AND sa.shift_date  = @d
                                 AND (@t::uuid IS NULL OR sa.tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@d", NpgsqlDbType.Date).Value = shiftDate;
        AddTenant(cmd, tenantScope);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        return TryReadAssignment(r, _log);
    }

    /// <summary>
    /// UPSERT <c>(employee_id, shift_date)</c> unikal açarı üzərində — cədvəldəki
    /// <c>shift_assignments_employee_id_shift_date_key</c> ilə eyni cüt.
    /// DSN yoxdursa açıq istisna: növbə planı sükutla itsə, işçi növbəti gün
    /// «planlaşdırılmamış» görünüb gecikmə hesablanmayan vəziyyətə düşərdi.
    /// </summary>
    public async Task SaveAssignmentAsync(
        TenantScope tenantScope, ShiftAssignment assignment, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        ArgumentNullException.ThrowIfNull(assignment);
        AssertTenantMatch(tenantScope, assignment.TenantId, "shift_assignment.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — növbə təyinatı yazıla bilmədi.");

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.shift_assignments
                (id, tenant_id, employee_id, shift_date, work_mode_id,
                 is_off_day, assigned_by, source, updated_at)
            VALUES
                (@id, @t, @e, @d, @mode, @off, @by, @source, now())
            ON CONFLICT (employee_id, shift_date) DO UPDATE SET
                work_mode_id = EXCLUDED.work_mode_id,
                is_off_day   = EXCLUDED.is_off_day,
                assigned_by  = EXCLUDED.assigned_by,
                source       = EXCLUDED.source,
                updated_at   = now()", session.Connection);

        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = assignment.AssignmentId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = assignment.TenantId;
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = assignment.EmployeeId;
        cmd.Parameters.Add("@d", NpgsqlDbType.Date).Value = assignment.ShiftDate;
        cmd.Parameters.Add("@mode", NpgsqlDbType.Uuid).Value = (object?)assignment.WorkModeId ?? DBNull.Value;
        cmd.Parameters.Add("@off", NpgsqlDbType.Boolean).Value = assignment.IsOffDay;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = (object?)assignment.AssignedBy ?? DBNull.Value;
        cmd.Parameters.Add("@source", NpgsqlDbType.Text).Value = SourceToDb(assignment.Source);

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Planı tamamilə silir. Silmə audit-kritik deyil (plan gələcəyə aiddir,
    /// baş vermiş hadisə deyil) — amma DSN yoxdursa yenə açıq istisna atılır, əks halda
    /// admin «sildim» görüb sətrin qaldığını bilməzdi.</summary>
    public async Task ClearAssignmentAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly shiftDate, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — növbə təyinatı silinə bilmədi.");

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            DELETE FROM kompasos.shift_assignments
             WHERE employee_id = @e
               AND shift_date  = @d
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@d", NpgsqlDbType.Date).Value = shiftDate;
        AddTenant(cmd, tenantScope);

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ShiftAssignment>> ListRangeAsync(
        TenantScope tenantScope,
        DateOnly start,
        DateOnly end,
        IReadOnlyCollection<Guid>? storeIds = null,
        IReadOnlyCollection<Guid>? employeeIds = null,
        bool includeStorelessEmployees = false,
        CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var list = new List<ShiftAssignment>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        // Massiv parametrləri (`= ANY(@…)`) — dəyişən sayda IN siyahısının parametrli forması.
        // `@x::uuid[] IS NULL` qolu süzgəcin ÜMUMİYYƏTLƏ tətbiq olunmaması halını verir.
        // `employees` JOIN-i YALNIZ mağaza süzgəci üçündür (bax sinif başlığı).
        await using var cmd = new NpgsqlCommand(
            SelectColumns + @"
              JOIN kompasos.employees emp ON emp.id = sa.employee_id
             WHERE sa.shift_date >= @from
               AND sa.shift_date <= @to
               AND (@t::uuid IS NULL OR sa.tenant_id = @t)
               AND (@employees::uuid[] IS NULL OR sa.employee_id = ANY(@employees))
               AND (@stores::uuid[]    IS NULL OR emp.store_id   = ANY(@stores)
                                               OR (@storeless AND emp.store_id IS NULL))
             ORDER BY sa.shift_date, sa.employee_id", session.Connection);
        cmd.Parameters.Add("@from", NpgsqlDbType.Date).Value = start;
        cmd.Parameters.Add("@to", NpgsqlDbType.Date).Value = end;
        AddTenant(cmd, tenantScope);
        cmd.Parameters.Add("@employees", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value = ToArrayOrNull(employeeIds);
        cmd.Parameters.Add("@stores", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value = ToArrayOrNull(storeIds);
        // Filialsız işçi: sətir siyahısı onu göstərir, deməli planı da görünməlidir
        // (bax portun `includeStorelessEmployees` şərhi).
        cmd.Parameters.Add("@storeless", NpgsqlDbType.Boolean).Value = includeStorelessEmployees;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var row = TryReadAssignment(r, _log);
            if (row is not null) list.Add(row);
        }
        return list;
    }

    private static object ToArrayOrNull(IReadOnlyCollection<Guid>? ids)
    {
        if (ids is not { Count: > 0 }) return DBNull.Value;
        var array = new Guid[ids.Count];
        var i = 0;
        foreach (var id in ids) array[i++] = id;
        return array;
    }

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;

    /// <summary>
    /// <see cref="ShiftAssignment"/> konstruktoru DB <c>chk_shift_mode</c>-u təkrarlayır
    /// (iş günündə rejim MƏCBURİ, istirahət günündə QADAĞAN). CHECK-i olmayan köhnə bazada
    /// belə bir sətir varsa, istisna BÜTÜN matrisi çökdürərdi — ona görə sətir buraxılır,
    /// LAKİN <c>LogError</c> ilə (sükutlu atlama yox: sətrin ID-si log-da görünür ki, HR düzəltsin).
    /// </summary>
    private static ShiftAssignment? TryReadAssignment(NpgsqlDataReader r, ILogger log)
    {
        var id = r.GetGuid(0);
        try
        {
            return new ShiftAssignment(
                assignmentId: id,
                tenantId: r.GetGuid(1),
                employeeId: r.GetGuid(2),
                shiftDate: r.GetFieldValue<DateOnly>(3),
                isOffDay: r.GetBoolean(4),
                workModeId: r.IsDBNull(5) ? null : r.GetGuid(5),
                assignedBy: r.IsDBNull(6) ? null : r.GetGuid(6),
                source: SourceFromDb(r.GetString(7)));
        }
        catch (InvalidOperationException ex)
        {
            log.LogError(ex, "SHIFT_ASSIGNMENT_INVALID id={Id} — chk_shift_mode pozulub, sətir siyahıdan çıxarıldı.", id);
            return null;
        }
    }

    private static string SourceToDb(ShiftSource s) => s switch
    {
        ShiftSource.AdminMatrix => "ADMIN_MATRIX",
        ShiftSource.ShiftSwap => "SHIFT_SWAP",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum növbə mənbəyi."),
    };

    private static ShiftSource SourceFromDb(string s) => s switch
    {
        "ADMIN_MATRIX" => ShiftSource.AdminMatrix,
        "SHIFT_SWAP" => ShiftSource.ShiftSwap,
        _ => throw new NotSupportedException($"Naməlum növbə mənbəyi DB-dən gəldi: {s}"),
    };
}
