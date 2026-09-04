using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Shifts;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 3 — <see cref="IShiftSwapRepository"/> → <c>kompasos.shift_swap_requests</c>.
/// <para>
/// <b><c>store_id</c> BU CƏDVƏLDƏ YOXDUR:</b> <see cref="ShiftSwapRequest.StoreId"/>
/// <c>employees.store_id</c>-dən JOIN ilə gəlir (<see cref="ListPendingAsync"/> mağaza süzgəci
/// də eyni JOIN üzərindədir). Sorğuya mağazanı DONDURMAQ səhv olardı: işçi transfer olsa,
/// köhnə sətirdəki mağaza həqiqətdən qopardı — eyni əsaslandırma
/// <see cref="SupabaseShiftPlanningRepository"/>-də də var.
/// </para>
/// <para>
/// <b><c>status</c> Postgres enum-udur</b> (<c>kompasos.shift_swap_status</c>) — oxuda
/// <c>::text</c>, yazıda <c>::kompasos.shift_swap_status</c> cast-ı verilir.
/// </para>
/// </summary>
public sealed class SupabaseShiftSwapRepository : TenantScopedRepositoryBase, IShiftSwapRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseShiftSwapRepository> _log;

    public SupabaseShiftSwapRepository(IConfigManager config, ILogger<SupabaseShiftSwapRepository> log)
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
        SELECT r.id, r.tenant_id, r.employee_id, r.target_date, r.requested_mode_id,
               r.reason, r.status::text, r.manager_note, r.manager_id,
               r.decided_by, r.decision_reason, r.decided_at, r.created_at,
               emp.store_id
        FROM kompasos.shift_swap_requests r
        JOIN kompasos.employees emp ON emp.id = r.employee_id";

    public async Task<ShiftSwapRequest?> GetByIdAsync(
        Guid tenantId, Guid requestId, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE r.id = @id AND (@t::uuid IS NULL OR r.tenant_id = @t)",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = requestId;
        AddTenant(cmd, scope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadRequest(r) : null;
    }

    /// <summary>DSN yoxdursa açıq istisna — təsdiq/rədd qərarı sükutla itməməlidir.</summary>
    public async Task SaveAsync(ShiftSwapRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var scope = Wave3ScopeHelper.ToScope(request.TenantId);
        AssertTenantScope(scope);
        AssertTenantMatch(scope, request.TenantId, "shift_swap.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — növbə dəyişmə sorğusu yazıla bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        // `target_date`, `reason`, `employee_id` UPDATE siyahısında YOXDUR — sorğunun
        // məzmunu göndərildikdən sonra dəyişməzdir, yalnız QƏRAR sahələri yenilənir.
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.shift_swap_requests
                (id, tenant_id, employee_id, target_date, requested_mode_id, reason,
                 status, manager_note, manager_id,
                 decided_by, decision_reason, decided_at, created_at)
            VALUES
                (@id, @t, @e, @date, @mode, @reason,
                 @status::kompasos.shift_swap_status, @managerNote, @managerId,
                 @decidedBy, @decisionReason, @decidedAt, @createdAt)
            ON CONFLICT (id) DO UPDATE SET
                requested_mode_id = EXCLUDED.requested_mode_id,
                status            = EXCLUDED.status,
                manager_note      = EXCLUDED.manager_note,
                manager_id        = EXCLUDED.manager_id,
                decided_by        = EXCLUDED.decided_by,
                decision_reason   = EXCLUDED.decision_reason,
                decided_at        = EXCLUDED.decided_at", session.Connection);

        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = request.Id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = request.TenantId;
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = request.EmployeeId;
        cmd.Parameters.Add("@date", NpgsqlDbType.Date).Value = request.TargetDate;
        cmd.Parameters.Add("@mode", NpgsqlDbType.Uuid).Value = (object?)request.RequestedModeId ?? DBNull.Value;
        cmd.Parameters.Add("@reason", NpgsqlDbType.Text).Value = request.Reason;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(request.Status);
        cmd.Parameters.Add("@managerNote", NpgsqlDbType.Text).Value = (object?)request.ManagerNote ?? DBNull.Value;
        cmd.Parameters.Add("@managerId", NpgsqlDbType.Uuid).Value = (object?)request.ManagerId ?? DBNull.Value;
        cmd.Parameters.Add("@decidedBy", NpgsqlDbType.Uuid).Value = (object?)request.DecidedBy ?? DBNull.Value;
        cmd.Parameters.Add("@decisionReason", NpgsqlDbType.Text).Value = (object?)request.DecisionReason ?? DBNull.Value;
        cmd.Parameters.Add("@decidedAt", NpgsqlDbType.TimestampTz).Value = (object?)request.DecidedAt ?? DBNull.Value;
        cmd.Parameters.Add("@createdAt", NpgsqlDbType.TimestampTz).Value = request.CreatedAt;

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ShiftSwapRequest>> ListPendingAsync(
        Guid tenantId, Guid? storeId = null, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var list = new List<ShiftSwapRequest>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + @" WHERE r.status::text = 'PENDING_APPROVAL'
                                 AND (@t::uuid IS NULL OR r.tenant_id = @t)
                                 AND (@store::uuid IS NULL OR emp.store_id = @store)
                               ORDER BY r.created_at", session.Connection);
        AddTenant(cmd, scope);
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = (object?)storeId ?? DBNull.Value;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(ReadRequest(r));
        return list;
    }

    /// <summary><paramref name="limit"/> defoltsuzdur (interfeys sənədi) — buraya
    /// çatan dəyər parametrləşdirilmiş <c>LIMIT</c>-ə gedir, sətir birləşdirmə YOX.</summary>
    public async Task<IReadOnlyList<ShiftSwapRequest>> ListForEmployeeAsync(
        Guid tenantId, Guid employeeId, int limit, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var list = new List<ShiftSwapRequest>();
        if (limit <= 0) return list;

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + @" WHERE r.employee_id = @e
                                 AND (@t::uuid IS NULL OR r.tenant_id = @t)
                               ORDER BY r.created_at DESC
                               LIMIT @limit", session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        AddTenant(cmd, scope);
        cmd.Parameters.Add("@limit", NpgsqlDbType.Integer).Value = limit;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(ReadRequest(r));
        return list;
    }

    public async Task<ShiftSwapRequest?> FindOpenForDateAsync(
        Guid tenantId, Guid employeeId, DateOnly targetDate, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + @" WHERE r.employee_id = @e
                                 AND r.target_date = @d
                                 AND r.status::text = 'PENDING_APPROVAL'
                                 AND (@t::uuid IS NULL OR r.tenant_id = @t)
                               ORDER BY r.created_at
                               LIMIT 1", session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@d", NpgsqlDbType.Date).Value = targetDate;
        AddTenant(cmd, scope);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadRequest(r) : null;
    }

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;

    private static ShiftSwapRequest ReadRequest(NpgsqlDataReader r) =>
        ShiftSwapRequest.Reconstitute(
            requestId: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            employeeId: r.GetGuid(2),
            targetDate: r.GetFieldValue<DateOnly>(3),
            reason: r.GetString(5),
            createdAt: r.GetFieldValue<DateTimeOffset>(12).ToUniversalTime(),
            requestedModeId: r.IsDBNull(4) ? null : r.GetGuid(4),
            storeId: r.IsDBNull(13) ? null : r.GetGuid(13),
            status: StatusFromDb(r.GetString(6)),
            managerNote: r.IsDBNull(7) ? null : r.GetString(7),
            managerId: r.IsDBNull(8) ? null : r.GetGuid(8),
            decidedBy: r.IsDBNull(9) ? null : r.GetGuid(9),
            decisionReason: r.IsDBNull(10) ? null : r.GetString(10),
            decidedAt: r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11).ToUniversalTime());

    private static string StatusToDb(SwapStatus s) => s switch
    {
        SwapStatus.PendingApproval => "PENDING_APPROVAL",
        SwapStatus.Approved => "APPROVED",
        SwapStatus.Rejected => "REJECTED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum növbə dəyişmə statusu."),
    };

    private static SwapStatus StatusFromDb(string s) => s switch
    {
        "PENDING_APPROVAL" => SwapStatus.PendingApproval,
        "APPROVED" => SwapStatus.Approved,
        "REJECTED" => SwapStatus.Rejected,
        _ => throw new NotSupportedException($"Naməlum növbə dəyişmə statusu DB-dən gəldi: {s}"),
    };
}
