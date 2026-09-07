using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC v2 Faza 3.3 — <see cref="IEmployeeTransferRepository"/> → <c>kompasos.employee_transfer_requests</c>.
/// <para>
/// Kiosk «Filial köçürmə sorğusu» kartı bu adapterdən qidalanır. Əvvəl port üçün YALNIZ test
/// double-ları vardı və kart heç vaxt dolmurdu.
/// </para>
/// <para>
/// <b><c>status</c> <c>public.employee_transfer_status</c> enum-udur</b> (kompasos sxemində DEYİL —
/// sxem anlıq görüntüsü ilə təsdiqlənib). Müqayisə <c>::text</c> üzərindən aparılır
/// (<see cref="SupabaseShiftSwapRepository"/> ilə eyni qərar): enum-un hansı sxemdə yaşadığı
/// <c>search_path</c>-dan asılı olmasın deyə sorğuda sxem adı ilə cast YAZILMIR.
/// </para>
/// <para>
/// <b>Geri çəkmə (<c>WITHDRAWN</c>) üçün ayrıca DB dəyəri YOXDUR</b> — sorğu <c>REJECTED</c>-ə
/// keçir və <c>decided_by = requested_by</c> olur. Bu ayırd etmə domendədir
/// (<see cref="EmployeeTransferRequest.IsWithdrawn"/>), port heç nə uydurmur.
/// </para>
/// </summary>
public sealed class SupabaseEmployeeTransferRepository : TenantScopedRepositoryBase, IEmployeeTransferRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseEmployeeTransferRepository> _log;

    public SupabaseEmployeeTransferRepository(
        IConfigManager config, ILogger<SupabaseEmployeeTransferRepository> log)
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

    internal const string SelectColumns = @"
        SELECT r.id, r.tenant_id, r.employee_id, r.from_store_id, r.to_store_id,
               r.effective_date, r.reason, r.status::text, r.requested_by,
               r.decided_by, r.decision_reason, r.decided_at, r.created_at
        FROM kompasos.employee_transfer_requests r";

    /// <summary>Kiosk «Filial köçürmə sorğusu» kartının sorğusu — forması testlə kilidlənir
    /// (tenant + işçi süzgəci, yalnız <c>PENDING_APPROVAL</c>).</summary>
    internal static readonly string FindOpenForEmployeeSql = SelectColumns + @"
        WHERE r.employee_id = @e
          AND r.status::text = 'PENDING_APPROVAL'
          AND (@t::uuid IS NULL OR r.tenant_id = @t)
        ORDER BY r.created_at DESC
        LIMIT 1";

    /// <summary>
    /// #29 təsdiq növbəsi. Süzgəc <b>hər iki</b> filiala baxır (<c>from</c> VƏ <c>to</c>) —
    /// yalnız mənbəyə baxsaydıq, işçini QƏBUL EDƏN filialın meneceri sorğunu görməzdi.
    /// </summary>
    internal static readonly string ListPendingSql = SelectColumns + @"
        WHERE r.status::text = 'PENDING_APPROVAL'
          AND (@t::uuid IS NULL OR r.tenant_id = @t)
          AND (@s::uuid IS NULL OR r.from_store_id = @s OR r.to_store_id = @s)
        ORDER BY r.created_at";

    public async Task<IReadOnlyList<EmployeeTransferRequest>> ListPendingAsync(
        Guid tenantId, Guid? storeId = null, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            // Oxu yolu — DSN yoxdursa boş siyahı normaldır, lakin SƏSSİZ deyil: təsdiqçi
            // «sorğu yoxdur» görəndə səbəbin konfiqurasiya olduğunu jurnaldan tapa bilməlidir.
            _log.LogWarning("TRANSFER_INBOX_NO_DSN — Postgres bağlantısı konfiqurasiya olunmayıb.");
            return Array.Empty<EmployeeTransferRequest>();
        }

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(ListPendingSql, session.Connection);
        AddTenant(cmd, scope);
        cmd.Parameters.Add("@s", NpgsqlDbType.Uuid).Value = (object?)storeId ?? DBNull.Value;

        var rows = new List<EmployeeTransferRequest>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) rows.Add(ReadRequest(reader));
        return rows;
    }

    public async Task<EmployeeTransferRequest?> GetByIdAsync(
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

    /// <summary>
    /// AÇIQ = <c>PENDING_APPROVAL</c>. Qərar almış sorğu «açıq» DEYİL: use case bu metodla
    /// ikinci sorğunu bloklayır (<c>TransferOutcome.AlreadyOpen</c>), kiosk kartı isə eyni
    /// nəticəni «Baxılır» kimi göstərir — hər iki oxucu üçün semantika eynidir.
    /// <para>
    /// <b>Bağlantı yoxdursa <c>null</c> qaytarılır, istisna ATILMIR:</b> burada boşluq
    /// «açıq sorğu yoxdur» deməkdir və kart onu BOŞLUQ kimi göstərir — mövcud olmayan bir
    /// hüququn itdiyini bildirmir (cərimə kartından fərqli hal, bax
    /// <see cref="IFineRepository.ListVisibleForEmployeeAsync"/>). Yenə də çağıran tərəf
    /// (use case) burada <c>null</c>-u «yeni sorğu göndərilə bilər» kimi oxuyur, ona görə
    /// konfiqurasiya çatışmazlığı log-a yazılır.
    /// </para>
    /// </summary>
    public async Task<EmployeeTransferRequest?> FindOpenForEmployeeAsync(
        Guid tenantId, Guid employeeId, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            _log.LogWarning(
                "TRANSFER_OPEN_LOOKUP_NO_DSN emp={Emp} — Postgres bağlantısı konfiqurasiya olunmayıb.",
                employeeId);
            return null;
        }

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(FindOpenForEmployeeSql, session.Connection);
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        AddTenant(cmd, scope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadRequest(r) : null;
    }

    /// <summary>
    /// <c>INSERT ... ON CONFLICT (id) DO UPDATE</c>. <c>reason</c>, <c>employee_id</c>,
    /// <c>from_store_id</c>, <c>to_store_id</c> və <c>requested_by</c> YENİLƏNMİR: sorğunun
    /// məzmunu göndərildiyi anın faktıdır — sonradan dəyişdirilməsi «mən başqa şey yazmışdım»
    /// mübahisəsini mümkün edərdi (Python <c>PostgresEmployeeTransferRequestRepository.save</c>
    /// ilə eyni qərar).
    /// </summary>
    public async Task SaveAsync(EmployeeTransferRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var scope = Wave3ScopeHelper.ToScope(request.TenantId);
        AssertTenantScope(scope);
        AssertTenantMatch(scope, request.TenantId, "employee_transfer.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — köçürmə sorğusu yazıla bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.employee_transfer_requests
                (id, tenant_id, employee_id, from_store_id, to_store_id, effective_date,
                 reason, status, requested_by, decided_by, decision_reason, decided_at, created_at)
            VALUES
                (@id, @t, @e, @from, @to, @effective,
                 @reason, @status::employee_transfer_status, @requestedBy,
                 @decidedBy, @decisionReason, @decidedAt, @createdAt)
            ON CONFLICT (id) DO UPDATE SET
                effective_date  = EXCLUDED.effective_date,
                status          = EXCLUDED.status,
                decided_by      = EXCLUDED.decided_by,
                decision_reason = EXCLUDED.decision_reason,
                decided_at      = EXCLUDED.decided_at", session.Connection);

        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = request.Id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = request.TenantId;
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = request.EmployeeId;
        cmd.Parameters.Add("@from", NpgsqlDbType.Uuid).Value = request.FromStoreId;
        cmd.Parameters.Add("@to", NpgsqlDbType.Uuid).Value = request.ToStoreId;
        cmd.Parameters.Add("@effective", NpgsqlDbType.Date).Value = (object?)request.EffectiveDate ?? DBNull.Value;
        cmd.Parameters.Add("@reason", NpgsqlDbType.Text).Value = request.Reason;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(request.Status);
        cmd.Parameters.Add("@requestedBy", NpgsqlDbType.Uuid).Value = request.RequestedBy;
        cmd.Parameters.Add("@decidedBy", NpgsqlDbType.Uuid).Value = (object?)request.DecidedBy ?? DBNull.Value;
        cmd.Parameters.Add("@decisionReason", NpgsqlDbType.Text).Value = (object?)request.DecisionReason ?? DBNull.Value;
        cmd.Parameters.Add("@decidedAt", NpgsqlDbType.TimestampTz).Value = (object?)request.DecidedAt ?? DBNull.Value;
        cmd.Parameters.Add("@createdAt", NpgsqlDbType.TimestampTz).Value = request.CreatedAt;

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;

    private static EmployeeTransferRequest ReadRequest(NpgsqlDataReader r) =>
        EmployeeTransferRequest.Reconstitute(
            requestId: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            employeeId: r.GetGuid(2),
            fromStoreId: r.GetGuid(3),
            toStoreId: r.GetGuid(4),
            reason: r.GetString(6),
            requestedBy: r.GetGuid(8),
            createdAt: r.GetFieldValue<DateTimeOffset>(12).ToUniversalTime(),
            effectiveDate: r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5),
            status: StatusFromDb(r.GetString(7)),
            decidedBy: r.IsDBNull(9) ? null : r.GetGuid(9),
            decisionReason: r.IsDBNull(10) ? null : r.GetString(10),
            decidedAt: r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11).ToUniversalTime());

    private static string StatusToDb(TransferStatus s) => s switch
    {
        TransferStatus.PendingApproval => "PENDING_APPROVAL",
        TransferStatus.Approved => "APPROVED",
        TransferStatus.Rejected => "REJECTED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum köçürmə statusu."),
    };

    private static TransferStatus StatusFromDb(string s) => s switch
    {
        "PENDING_APPROVAL" => TransferStatus.PendingApproval,
        "APPROVED" => TransferStatus.Approved,
        "REJECTED" => TransferStatus.Rejected,
        _ => throw new NotSupportedException($"Naməlum köçürmə statusu DB-dən gəldi: {s}"),
    };
}
