using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 4, 6 — <see cref="IFineRepository"/> tenant DB üzərində. Sütun adları
/// Python versiyasının HƏQİQİ <c>fines</c>/<c>fine_appeals</c> sxeması ilə eynidir
/// (bax <c>src/infrastructure/persistence/repositories.py::PostgresFineRepository</c>)
/// — hər iki port EYNİ Postgres bazasını paylaşır (CLAUDE.md §7), C# tərəf miqrasiya
/// yaratmır, yalnız mövcud cədvələ oxuyub-yazır.
/// <para>
/// <b><c>original_amount</c> niyə yoxdur:</b> <c>fines</c> cədvəlində belə sütun
/// YOXDUR (Python sxemasında da yoxdur) — bərpa olunan aqreqatda
/// <see cref="Fine.OriginalAmount"/> həmişə DB-dəki CARİ <c>amount</c>-a bərabər olur.
/// Bu, bu port tərəfindən yaradılan qüsur DEYİL, Python <c>fine_from_row</c>-un HƏRFİ
/// eyni davranışıdır.
/// </para>
/// <para>
/// <b><c>appeal_window_hours</c> niyə oxunmur/yazılmır:</b> sütun cədvəldə yoxdur —
/// nəşr anında hesablanmış NƏTİCƏ (<c>appeal_window_closes_at</c>) tək mənbədir.
/// Bərpa olunan aqreqat <see cref="Fine.DefaultAppealWindowHours"/> ilə doğulur, bunun
/// TƏSİRİ yoxdur, çünki <c>AppealWindowClosesAt</c> bərpadan SONRA üzərinə yazılır.
/// </para>
/// </summary>
public sealed class SupabaseFineRepository : TenantScopedRepositoryBase, IFineRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseFineRepository> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _initGate = new(1, 1);

    /// <summary>Cədvəl mövcudluğu bir dəfə yoxlanılır — hər sorğuda
    /// <c>information_schema</c>-ya getmək lazımsız gecikmə yaradardı.</summary>
    private bool? _tableExists;

    public SupabaseFineRepository(IConfigManager config, ILogger<SupabaseFineRepository> log)
    {
        _config = config;
        _log = log;
    }

    // Naxış: SupabaseEmployeeCredentialsStore ilə EYNİ lazy-source qapısı.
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

    /// <summary>Cədvəl yoxdursa açıq runtime xətası atır — bu, TODO deyil, DDL
    /// çatışmazlığının ETİRAFIDIR (CLAUDE.md: placeholder qadağandır, amma mənalı
    /// runtime xəta icazəlidir).</summary>
    private async Task EnsureTableExistsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'fines')", conn);
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        _tableExists = exists;
        if (!exists)
            throw new NotSupportedException(
                "kompasos.fines cədvəli mövcud deyil — DDL-i tətbiq et (baza Python quraşdırıcısı ilə idarə olunur, CLAUDE.md §7).");
    }

    /// <summary><c>has_open_appeal</c> — SAXLANILAN sütun DEYİL, <c>fine_appeals.status</c>-un
    /// TÖRƏMƏSİ (Python <c>_UNDECIDED_APPEAL_EXISTS</c> ilə eyni EXISTS şərti, M-6): <c>PENDING</c>
    /// və <c>EXPIRED</c> hər ikisi QƏRARSIZ sayılır — <c>EXPIRED</c> "rədd" demək deyil, HR-ın
    /// gecikməsidir, ona görə cərimə yenə mübahisəli qalır.</summary>
    private const string SelectColumns = @"
        SELECT f.id, f.tenant_id, f.employee_id, f.store_id, f.source, f.fine_type_id,
               f.leave_request_id, f.amount, f.issued_by, f.photo_evidence_url,
               f.status, f.published_at, f.reviewed_by, f.review_decision_reason,
               f.reversed_by, f.reversed_at, f.reversal_reason,
               f.appeal_window_closes_at, f.exported_period, f.review_batch_id,
               f.idempotency_key, f.created_at,
               EXISTS (SELECT 1 FROM kompasos.fine_appeals fa
                       WHERE fa.fine_id = f.id AND fa.status IN ('PENDING', 'EXPIRED')) AS has_open_appeal
        FROM kompasos.fines f";

    /// <summary>
    /// Wave 7-dən əvvəlki tenant-siz oxu. Backwards-compat üçün saxlanılır amma
    /// yeni tenant-aware overload-a <see cref="TenantScope.Root"/> ilə düşür (cross-tenant
    /// oxu vendor/master üçün bilərəkdən açıq qalır).
    /// </summary>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<Fine?> GetByIdAsync(Guid fineId, CancellationToken cancellationToken = default) =>
        GetByIdAsync(TenantScope.Root, fineId, cancellationToken);

    /// <summary>
    /// Tenant-scope-lu id-üzərindən oxu. Root scope halında (vendor cross-tenant analytics)
    /// SQL şərti <c>@tenantId::uuid IS NULL</c> ilə süzgəci ötürür — <see cref="TenantScope.IsRoot"/>
    /// true olanda parametr NULL göndərilir və planlaşdırıcı ikinci şərti short-circuit edir.
    /// Adi tenant scope halında <c>f.tenant_id = @tenantId</c> ilə fail-closed filter.
    /// </summary>
    public async Task<Fine?> GetByIdAsync(TenantScope tenantScope, Guid fineId, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;
        // Wave 8 B3: OpenScopedAsync GUC-ları (app.tenant_id / app.is_master) qurur — SQL WHERE ilə
        // ikinci qat (defense-in-depth) birgə işləyir. RLS policy əlavə olunanda kod dəyişikliyi tələb olunmur.
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await EnsureTableExistsAsync(session.Connection, cancellationToken).ConfigureAwait(false);
        // WHERE (@tenantId::uuid IS NULL OR f.tenant_id = @tenantId): Root scope halında @tenantId
        // NULL — vendor cross-tenant sorğu üçün süzgəc atılır; adi scope halında sərt filter.
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE f.id = @id AND (@tenantId::uuid IS NULL OR f.tenant_id = @tenantId)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = fineId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await r.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadFine(r) : null;
    }

    // Wave 8 B3-ə qədərki köhnə imza — çağırılan qol Root scope-a düşür (backwards compat).
    // Yeni kod TenantScope overload-una köçürülür; kompilyator [Obsolete] warning verir ki,
    // hələ görünməyən köhnə çağırış yerləri code-review-də tapılsın.
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<Fine?> FindByIdempotencyKeyAsync(Guid tenantId, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        var scope = tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId);
        return FindByIdempotencyKeyAsync(scope, idempotencyKey, cancellationToken);
    }

    /// <summary>Tenant-scope-lu idempotentlik axtarışı. Root scope halında tenant süzgəci
    /// atılır — vendor cross-tenant reconciliation nadir haldadır və audit izində
    /// Master aktoru ilə birgə görünür.</summary>
    public async Task<Fine?> FindByIdempotencyKeyAsync(TenantScope tenantScope, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await EnsureTableExistsAsync(session.Connection, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE f.idempotency_key = @key AND (@tenantId::uuid IS NULL OR f.tenant_id = @tenantId)",
            session.Connection);
        cmd.Parameters.Add("@key", NpgsqlDbType.Uuid).Value = idempotencyKey;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await r.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadFine(r) : null;
    }

    /// <summary><c>'PENDING_REVIEW'</c> SABİT SƏTİR kimi yazılıb, parametr YOX —
    /// Python-un <c>_PENDING_REVIEW_LITERAL</c> qeydi ilə eyni səbəb: qismən indeks
    /// (<c>WHERE status = 'PENDING_REVIEW'</c>) yalnız literal predikatla uyğunlaşır,
    /// parametrləşdirilmiş <c>status = @p</c> planlaşdırıcıya bunu SÜBUT ETMİR.</summary>
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid tenantId, Guid storeId, CancellationToken cancellationToken = default)
    {
        var scope = tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId);
        return ListPendingReviewAsync(scope, storeId, cancellationToken);
    }

    public async Task<IReadOnlyList<Fine>> ListPendingReviewAsync(TenantScope tenantScope, Guid storeId, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<Fine>();
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await EnsureTableExistsAsync(session.Connection, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + @" WHERE f.store_id = @storeId
                                 AND f.status = 'PENDING_REVIEW'
                                 AND (@tenantId::uuid IS NULL OR f.tenant_id = @tenantId)
                               ORDER BY f.created_at", session.Connection);
        cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = storeId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            list.Add(ReadFine(r));
        return list;
    }

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task SaveAsync(Fine fine, CancellationToken cancellationToken = default) =>
        // Backwards-compat: köhnə çağırış yeri hələ scope ötürmür — aqreqatın öz TenantId-si
        // ilə scope qururuq. Bu, Root-a düşməkdən daha SƏRT davranışdır (uyğunlaşdırma trivial).
        SaveAsync(
            fine.TenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(fine.TenantId),
            fine,
            cancellationToken);

    /// <summary>
    /// <c>INSERT ... ON CONFLICT (id) DO UPDATE</c> — Python <c>PostgresFineRepository.save()</c>
    /// ilə eyni naxış. <c>created_at</c> siyahıda YOXDUR: TIME-1 zəmanəti,
    /// <c>enforce_server_created_at</c> BEFORE INSERT trigger-i onu <c>now()</c> ilə əvəzləyir
    /// (client dəyəri göndərilsə belə) — CLAUDE.md §4 "Vaxt".
    /// <para>
    /// <b>Wave 8 B3 scope yoxlaması:</b> <see cref="TenantScope.Assert"/> aqreqatın
    /// <see cref="Fine.TenantId"/>-si ilə çağıran scope-un uyğunluğunu yoxlayır (Root scope
    /// halında yoxlama sükutla keçir — vendor cross-tenant yazma bilərəkdən icazəlidir).
    /// Uyğunsuzluqda <c>TenantMismatchException</c> atılır; DB-yə heç nə yazılmır (fail-closed).
    /// </para>
    /// </summary>
    public async Task SaveAsync(TenantScope tenantScope, Fine fine, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, fine.TenantId, "fine.save");

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — cərimə yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await EnsureTableExistsAsync(session.Connection, cancellationToken).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.fines
                (id, tenant_id, employee_id, store_id, source, fine_type_id,
                 leave_request_id, amount, fine_date, issued_by, photo_evidence_url,
                 status, published_at, reviewed_by, review_decision_reason,
                 reversed_by, reversed_at, reversal_reason, appeal_window_closes_at,
                 exported_period, review_batch_id, idempotency_key)
            VALUES
                (@id, @tenantId, @employeeId, @storeId, @source, @fineTypeId,
                 @leaveRequestId, @amount, @fineDate, @issuedBy, @photoEvidenceUrl,
                 @status, @publishedAt, @reviewedBy, @reviewDecisionReason,
                 @reversedBy, @reversedAt, @reversalReason, @appealWindowClosesAt,
                 @exportedPeriod, @reviewBatchId, @idempotencyKey)
            ON CONFLICT (id) DO UPDATE SET
                amount                  = EXCLUDED.amount,
                status                  = EXCLUDED.status,
                published_at            = EXCLUDED.published_at,
                reviewed_by             = EXCLUDED.reviewed_by,
                review_decision_reason  = EXCLUDED.review_decision_reason,
                reversed_by             = EXCLUDED.reversed_by,
                reversed_at             = EXCLUDED.reversed_at,
                reversal_reason         = EXCLUDED.reversal_reason,
                appeal_window_closes_at = EXCLUDED.appeal_window_closes_at,
                exported_period         = EXCLUDED.exported_period,
                review_batch_id         = EXCLUDED.review_batch_id,
                idempotency_key         = EXCLUDED.idempotency_key", session.Connection);

        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = fine.Id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = fine.TenantId;
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = fine.EmployeeId;
        cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = fine.StoreId;
        cmd.Parameters.Add("@source", NpgsqlDbType.Text).Value = SourceToDb(fine.Source);
        AddNullableGuid(cmd, "@fineTypeId", fine.FineTypeId);
        AddNullableGuid(cmd, "@leaveRequestId", fine.LeaveRequestId);
        cmd.Parameters.Add("@amount", NpgsqlDbType.Numeric).Value = fine.Amount.Amount;
        // `fine_date` hadisənin baş verdiyi GÜNDÜR (`issued_at`-in tarix hissəsi) — Python
        // `fine_to_params`-la eyni: aylıq icmal bu sütuna görə qruplaşır, yazılma anına (created_at) görə YOX.
        cmd.Parameters.Add("@fineDate", NpgsqlDbType.Date).Value = DateOnly.FromDateTime(fine.IssuedAt.UtcDateTime);
        AddNullableGuid(cmd, "@issuedBy", fine.IssuedBy);
        AddNullableText(cmd, "@photoEvidenceUrl", fine.PhotoEvidenceUrl);
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(fine.Status);
        AddNullableTimestamp(cmd, "@publishedAt", fine.PublishedAt);
        AddNullableGuid(cmd, "@reviewedBy", fine.ReviewedBy);
        AddNullableText(cmd, "@reviewDecisionReason", fine.ReviewDecisionReason);
        AddNullableGuid(cmd, "@reversedBy", fine.ReversedBy);
        AddNullableTimestamp(cmd, "@reversedAt", fine.ReversedAt);
        AddNullableText(cmd, "@reversalReason", fine.ReversalReason);
        AddNullableTimestamp(cmd, "@appealWindowClosesAt", fine.AppealWindowClosesAt);
        AddNullableText(cmd, "@exportedPeriod", fine.ExportedPeriod);
        AddNullableGuid(cmd, "@reviewBatchId", fine.ReviewBatchId);
        AddNullableGuid(cmd, "@idempotencyKey", fine.IdempotencyKey);

        // D7/SEC-8 qeydi: `uq_fines_manual_camera_idempotency_key` və
        // `uq_fines_one_live_auto_delay_per_leave` qismən unikal indeksləri DB tərəfində
        // QALIR (Python miqrasiyası, bu port onları YARATMIR — CLAUDE.md §7: "Miqrasiya YOX").
        // Onları tipli domen istisnalarına (Python `DuplicateFineSubmissionError`/
        // `ConcurrentVerificationConflictError`) tərcümə edən ekvivalent C# Core-da HƏLƏ
        // yoxdur — xam `PostgresException` (SqlState 23505) YUXARI SIZIR. Bu, sükutla udulma
        // DEYİL, açıq etiraf edilmiş boşluqdur (bax tapşırıq hesabatı).
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static Fine ReadFine(NpgsqlDataReader r)
    {
        var fineTypeId = r.IsDBNull(5) ? (Guid?)null : r.GetGuid(5);
        var leaveRequestId = r.IsDBNull(6) ? (Guid?)null : r.GetGuid(6);
        var issuedBy = r.IsDBNull(8) ? (Guid?)null : r.GetGuid(8);
        var photoEvidenceUrl = r.IsDBNull(9) ? null : r.GetString(9);
        var publishedAt = r.IsDBNull(11) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(11);
        var reviewedBy = r.IsDBNull(12) ? (Guid?)null : r.GetGuid(12);
        var reviewDecisionReason = r.IsDBNull(13) ? null : r.GetString(13);
        var reversedBy = r.IsDBNull(14) ? (Guid?)null : r.GetGuid(14);
        var reversedAt = r.IsDBNull(15) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(15);
        var reversalReason = r.IsDBNull(16) ? null : r.GetString(16);
        var appealWindowClosesAt = r.IsDBNull(17) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(17);
        var exportedPeriod = r.IsDBNull(18) ? null : r.GetString(18);
        var reviewBatchId = r.IsDBNull(19) ? (Guid?)null : r.GetGuid(19);
        var idempotencyKey = r.IsDBNull(20) ? (Guid?)null : r.GetGuid(20);

        return Fine.Reconstitute(
            id: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            employeeId: r.GetGuid(2),
            storeId: r.GetGuid(3),
            source: SourceFromDb(r.GetString(4)),
            amount: new Money(r.GetDecimal(7)),
            // `created_at` domen `IssuedAt`-in mənbəyidir — Python `_SELECT`-in
            // `created_at AS issued_at` sütunu ilə EYNİ qərar (`fine_date` yalnız
            // aylıq süzgəc üçündür, domen sahəsi deyil).
            issuedAt: r.GetFieldValue<DateTimeOffset>(21),
            fineTypeId: fineTypeId,
            leaveRequestId: leaveRequestId,
            issuedBy: issuedBy,
            photoEvidenceUrl: photoEvidenceUrl,
            idempotencyKey: idempotencyKey,
            status: StatusFromDb(r.GetString(10)),
            publishedAt: publishedAt,
            reviewedBy: reviewedBy,
            reviewDecisionReason: reviewDecisionReason,
            appealWindowClosesAt: appealWindowClosesAt,
            reversedBy: reversedBy,
            reversedAt: reversedAt,
            reversalReason: reversalReason,
            exportedPeriod: exportedPeriod,
            reviewBatchId: reviewBatchId,
            hasOpenAppeal: r.GetBoolean(22));
    }

    private static void AddNullableGuid(NpgsqlCommand cmd, string name, Guid? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.Uuid).Value = (object?)value ?? DBNull.Value;

    private static void AddNullableText(NpgsqlCommand cmd, string name, string? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.Text).Value = (object?)value ?? DBNull.Value;

    private static void AddNullableTimestamp(NpgsqlCommand cmd, string name, DateTimeOffset? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.TimestampTz).Value = (object?)value ?? DBNull.Value;

    private static string SourceToDb(FineSource s) => s switch
    {
        FineSource.AutoDelay => "AUTO_DELAY",
        FineSource.ManualCamera => "MANUAL_CAMERA",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum cərimə mənbəyi."),
    };

    private static FineSource SourceFromDb(string s) => s switch
    {
        "AUTO_DELAY" => FineSource.AutoDelay,
        "MANUAL_CAMERA" => FineSource.ManualCamera,
        _ => throw new NotSupportedException($"Naməlum cərimə mənbəyi DB-dən gəldi: {s}"),
    };

    // Köhnə `ACTIVE` dəyəri BURADA QƏSDƏN YOXDUR (miqrasiya 003 mövcud sətirləri
    // `ACTIVE` → `PUBLISHED` çevirib) — bax `FineStatus` enum şərhi.
    private static string StatusToDb(FineStatus s) => s switch
    {
        FineStatus.PendingReview => "PENDING_REVIEW",
        FineStatus.Published => "PUBLISHED",
        FineStatus.Reversed => "REVERSED",
        FineStatus.Reduced => "REDUCED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum cərimə statusu."),
    };

    private static FineStatus StatusFromDb(string s) => s switch
    {
        "PENDING_REVIEW" => FineStatus.PendingReview,
        "PUBLISHED" => FineStatus.Published,
        "REVERSED" => FineStatus.Reversed,
        "REDUCED" => FineStatus.Reduced,
        _ => throw new NotSupportedException($"Naməlum cərimə statusu DB-dən gəldi: {s}"),
    };
}
