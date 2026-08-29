using System;
using System.Collections.Generic;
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
/// SPEC Faza 7 — <see cref="IEmployeeDocumentRepository"/> tenant DB üzərində
/// (Python <c>employee_documents.py</c> repository güzgüsü).
/// <para>
/// <b>Fiziki DELETE yoxdur:</b> hər <see cref="SaveAsync(TenantScope, EmployeeDocument, CancellationToken)"/>
/// UPSERT-dir; deaktivasiya <c>is_active=FALSE</c>-a düşür və sətir qalır — SPEC-in «keçmiş növbə
/// nə üçün icazəli idi?» sualının cavabını itirməmək üçün.
/// </para>
/// <para>
/// <b><c>created_at</c> INSERT-də yazılmır:</b> <c>enforce_server_created_at</c> BEFORE INSERT
/// trigger-i onu <c>now()</c> ilə əvəzləyir (TIME-1 zəmanəti, CLAUDE.md §4).
/// </para>
/// <para>
/// <b>Wave 9 Batch B tenant scope:</b> hər DML-də <c>OpenScopedAsync</c> GUC-ları qurur
/// (app.tenant_id / app.is_master) və SQL WHERE <c>(@tenantId::uuid IS NULL OR tenant_id = @tenantId)</c>
/// ilə ikinci qat (defense-in-depth) — RLS policy əlavə olunanda kod dəyişikliyi tələb olunmur.
/// </para>
/// </summary>
public sealed class SupabaseEmployeeDocumentRepository : TenantScopedRepositoryBase, IEmployeeDocumentRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseEmployeeDocumentRepository> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private bool? _tableExists;

    public SupabaseEmployeeDocumentRepository(IConfigManager config, ILogger<SupabaseEmployeeDocumentRepository> log)
    {
        _config = config;
        _log = log;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        if (_source is not null) return _source;
        await _initGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_source is not null) return _source;
            var cfg = await _config.LoadAsync(ct).ConfigureAwait(false);
            if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn)) return null;
            _source = NpgsqlDataSource.Create(DsnConverter.ToNpgsql(cfg.PostgresDsn!));
            return _source;
        }
        finally { _initGate.Release(); }
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'employee_documents')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists != true)
            throw new NotSupportedException(
                "kompasos.employee_documents cədvəli mövcud deyil — DDL-i tətbiq et (baza Python quraşdırıcısı ilə idarə olunur, CLAUDE.md §7).");
    }

    private const string SelectColumns = @"
        SELECT id, tenant_id, employee_id, doc_type, doc_number, file_ref,
               expiry_date, is_blocking, uploaded_by, created_at, updated_at,
               is_active, deactivated_at, deactivated_by, deactivation_reason
          FROM kompasos.employee_documents";

    // Wave 9 Batch B-ə qədərki köhnə imza — çağıran hələ ötürməyibsə tenant-i scope-a çevirib
    // yeni yola düşürük. Guid.Empty gələrsə Root scope-una düşür (fallback, vendor path).
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<EmployeeDocument?> GetByIdAsync(Guid tenantId, Guid documentId, CancellationToken ct = default) =>
        GetByIdAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), documentId, ct);

    public async Task<EmployeeDocument?> GetByIdAsync(TenantScope tenantScope, Guid documentId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = documentId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadDocument(r) : null;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<EmployeeDocument>> ListForEmployeeAsync(
        Guid tenantId, Guid employeeId, CancellationToken ct = default) =>
        ListForEmployeeAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), employeeId, ct);

    public async Task<IReadOnlyList<EmployeeDocument>> ListForEmployeeAsync(
        TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<EmployeeDocument>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + @" WHERE employee_id = @employeeId
                                 AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
                               ORDER BY created_at DESC",
            session.Connection);
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(ReadDocument(r));
        return list;
    }

    /// <summary>
    /// <c>idx_employee_documents_blocking</c> qismən indeksi üçün SELECT — literal
    /// predikatlar (<c>is_active=TRUE AND is_blocking=TRUE</c>) planlaşdırıcıya indeksin
    /// istifadəsini SÜBUT edir (Python <c>SELECT ... WHERE ... = TRUE</c> ilə eyni).
    /// </summary>
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<EmployeeDocument>> ListBlockingForEmployeeAsync(
        Guid tenantId, Guid employeeId, CancellationToken ct = default) =>
        ListBlockingForEmployeeAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), employeeId, ct);

    public async Task<IReadOnlyList<EmployeeDocument>> ListBlockingForEmployeeAsync(
        TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<EmployeeDocument>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + @" WHERE employee_id = @employeeId
                                 AND is_active = TRUE AND is_blocking = TRUE
                                 AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
                               ORDER BY expiry_date NULLS LAST", session.Connection);
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(ReadDocument(r));
        return list;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<EmployeeDocument>> ListExpiringAsync(
        Guid tenantId, DateOnly asOf, int windowDays, CancellationToken ct = default) =>
        ListExpiringAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), asOf, windowDays, ct);

    public async Task<IReadOnlyList<EmployeeDocument>> ListExpiringAsync(
        TenantScope tenantScope, DateOnly asOf, int windowDays, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<EmployeeDocument>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);

        var threshold = asOf.AddDays(Math.Max(0, windowDays));
        // «bitmə pəncərəsi» [asOf, threshold] — müddətsiz sənəd (expiry_date IS NULL) YOXDUR
        // (xəbərdarlıq mənasız olardı).
        await using var cmd = new NpgsqlCommand(
            SelectColumns + @" WHERE is_active = TRUE
                                 AND expiry_date IS NOT NULL
                                 AND expiry_date BETWEEN @asOf AND @threshold
                                 AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
                               ORDER BY expiry_date", session.Connection);
        cmd.Parameters.Add("@asOf", NpgsqlDbType.Date).Value = asOf;
        cmd.Parameters.Add("@threshold", NpgsqlDbType.Date).Value = threshold;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(ReadDocument(r));
        return list;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    public Task SaveAsync(EmployeeDocument document, CancellationToken ct = default) =>
        SaveAsync(
            document.TenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(document.TenantId),
            document,
            ct);

    /// <summary>
    /// <b>Wave 9 Batch B scope yoxlaması:</b> <see cref="TenantScopedRepositoryBase.AssertTenantMatch"/>
    /// aqreqatın <see cref="EmployeeDocument.TenantId"/>-si ilə çağıran scope-un uyğunluğunu yoxlayır
    /// (Root scope halında yoxlama sükutla keçir — vendor cross-tenant yazma icazəlidir).
    /// Uyğunsuzluqda <c>TenantMismatchException</c> atılır; DB-yə heç nə yazılmır (fail-closed).
    /// </summary>
    public async Task SaveAsync(TenantScope tenantScope, EmployeeDocument document, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, document.TenantId, "employee_document.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — sənəd yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);

        // `doc_type` YARADILIŞDAN SONRA DƏYİŞMİR (bax EmployeeDocument başlığı) — UPDATE
        // hissəsində YOXDUR. `created_at` da yoxdur (TIME-1 trigger yazır).
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.employee_documents
                (id, tenant_id, employee_id, doc_type, doc_number, file_ref,
                 expiry_date, is_blocking, uploaded_by, updated_at,
                 is_active, deactivated_at, deactivated_by, deactivation_reason)
            VALUES
                (@id, @tenantId, @employeeId, @docType, @docNumber, @fileRef,
                 @expiryDate, @isBlocking, @uploadedBy, @updatedAt,
                 @isActive, @deactivatedAt, @deactivatedBy, @deactivationReason)
            ON CONFLICT (id) DO UPDATE SET
                doc_number          = EXCLUDED.doc_number,
                file_ref            = EXCLUDED.file_ref,
                expiry_date         = EXCLUDED.expiry_date,
                is_blocking         = EXCLUDED.is_blocking,
                updated_at          = EXCLUDED.updated_at,
                is_active           = EXCLUDED.is_active,
                deactivated_at      = EXCLUDED.deactivated_at,
                deactivated_by      = EXCLUDED.deactivated_by,
                deactivation_reason = EXCLUDED.deactivation_reason", session.Connection);

        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = document.Id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = document.TenantId;
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = document.EmployeeId;
        cmd.Parameters.Add("@docType", NpgsqlDbType.Text).Value = document.DocType;
        AddNullableText(cmd, "@docNumber", document.DocNumber);
        AddNullableText(cmd, "@fileRef", document.FileRef);
        AddNullableDate(cmd, "@expiryDate", document.ExpiryDate);
        cmd.Parameters.Add("@isBlocking", NpgsqlDbType.Boolean).Value = document.IsBlocking;
        AddNullableGuid(cmd, "@uploadedBy", document.UploadedBy);
        cmd.Parameters.Add("@updatedAt", NpgsqlDbType.TimestampTz).Value = document.UpdatedAt;
        cmd.Parameters.Add("@isActive", NpgsqlDbType.Boolean).Value = document.IsActive;
        AddNullableTimestamp(cmd, "@deactivatedAt", document.DeactivatedAt);
        AddNullableGuid(cmd, "@deactivatedBy", document.DeactivatedBy);
        AddNullableText(cmd, "@deactivationReason", document.DeactivationReason);

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static EmployeeDocument ReadDocument(NpgsqlDataReader r) => new(
        documentId: r.GetGuid(0),
        tenantId: r.GetGuid(1),
        employeeId: r.GetGuid(2),
        docType: r.GetString(3),
        docNumber: r.IsDBNull(4) ? null : r.GetString(4),
        fileRef: r.IsDBNull(5) ? null : r.GetString(5),
        expiryDate: r.IsDBNull(6) ? null : r.GetFieldValue<DateOnly>(6),
        isBlocking: r.GetBoolean(7),
        uploadedBy: r.IsDBNull(8) ? null : r.GetGuid(8),
        createdAt: r.GetFieldValue<DateTimeOffset>(9),
        updatedAt: r.GetFieldValue<DateTimeOffset>(10),
        isActive: r.GetBoolean(11),
        deactivatedAt: r.IsDBNull(12) ? null : r.GetFieldValue<DateTimeOffset>(12),
        deactivatedBy: r.IsDBNull(13) ? null : r.GetGuid(13),
        deactivationReason: r.IsDBNull(14) ? null : r.GetString(14));

    private static void AddNullableGuid(NpgsqlCommand cmd, string name, Guid? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.Uuid).Value = (object?)value ?? DBNull.Value;

    private static void AddNullableText(NpgsqlCommand cmd, string name, string? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.Text).Value = (object?)value ?? DBNull.Value;

    private static void AddNullableDate(NpgsqlCommand cmd, string name, DateOnly? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.Date).Value = (object?)value ?? DBNull.Value;

    private static void AddNullableTimestamp(NpgsqlCommand cmd, string name, DateTimeOffset? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.TimestampTz).Value = (object?)value ?? DBNull.Value;
}
