using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Tasks;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using TaskStatus = KompasOS.Core.Domain.Tasks.TaskStatus;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 6 — <see cref="ITaskRepository"/> → <c>kompasos.tasks</c> + <c>kompasos.task_evidence</c>.
/// <para>
/// Kiosk «Tapşırıqlar» kartı <see cref="ListOpenForAssigneeAsync"/>-dən qidalanır. Bu port üçün
/// əvvəl HEÇ BİR produksiya adapteri yox idi (yalnız test double-ları) — kart həmişə boş idi.
/// </para>
/// <para>
/// <b>Sübut URL-ləri ARRAY alt-sorğusu ilə gəlir, tapşırıq başına ayrı sorğu ilə YOX:</b>
/// 30 tapşırıq üçün 31 gediş-gəliş klassik N+1 olardı. Alt-sorğu <c>task_evidence.task_id</c>
/// üzərindən işləyir və sıra <c>uploaded_at</c>-a görə sabitdir.
/// </para>
/// <para>
/// <b><c>status</c> Postgres enum-udur</b> (<c>kompasos.task_status</c>): oxuda <c>::text</c>,
/// yazıda <c>::kompasos.task_status</c> cast-ı verilir. <c>priority</c> və <c>source</c> isə
/// <c>text</c> + CHECK-dir — onlar üçün cast yoxdur.
/// </para>
/// </summary>
public sealed class SupabaseTaskRepository : TenantScopedRepositoryBase, ITaskRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseTaskRepository> _log;

    public SupabaseTaskRepository(IConfigManager config, ILogger<SupabaseTaskRepository> log)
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

    internal const string SelectColumns = @"
        SELECT t.id, t.tenant_id, t.store_id, t.title, t.description,
               t.assignee_id, t.assigned_by, t.deadline, t.status::text,
               t.completed_at, t.reviewed_by, t.reviewed_at, t.reject_reason,
               t.escalated_at, t.created_at, t.source, t.priority,
               t.requires_evidence, t.submitted_at, t.cancelled_at,
               ARRAY(SELECT ev.file_url
                       FROM kompasos.task_evidence ev
                      WHERE ev.task_id = t.id
                      ORDER BY ev.uploaded_at) AS evidence_urls
        FROM kompasos.tasks t";

    /// <summary>«Bağlanmamış» statuslar — <c>TaskStatusExtensions.IsOutstanding</c>-in SQL güzgüsü.
    /// Literal siyahı kimi yazılıb (parametr yox): <c>idx_tasks_assignee</c> və
    /// <c>idx_tasks_overdue</c> qismən/kompozit indeksləri yalnız literal predikatla uyğunlaşır
    /// (<see cref="SupabaseFineRepository"/>-dəki eyni əsaslandırma).</summary>
    private const string OutstandingStatusFilter = " t.status NOT IN ('APPROVED', 'CANCELLED') ";

    /// <summary>Kiosk «Tapşırıqlar» kartının sorğusu — forması testlə kilidlənir
    /// (tenant + <c>assignee_id</c> süzgəci, bağlanmamış statuslar, sübutların N+1-siz oxunması).</summary>
    internal static readonly string ListOpenForAssigneeSql = SelectColumns + @"
        WHERE t.assignee_id = @assignee
          AND" + OutstandingStatusFilter + @"
          AND (@t::uuid IS NULL OR t.tenant_id = @t)
        ORDER BY t.deadline";

    /// <summary>
    /// <see cref="StoreScope"/> kəsimi ilə oxuyan İKİ sorğunun ORTAQ <c>WHERE</c> başlığı.
    ///
    /// <para>
    /// <b>Tenant süzgəci SƏRTDİR</b> (<c>t.tenant_id = @t</c>), bu faylın digər sorğularındakı
    /// <c>(@t::uuid IS NULL OR …)</c> formasında DEYİL: həmin forma Root scope-un cross-tenant
    /// oxumasına qəsdən açılmış qapıdır, burada isə Root
    /// <see cref="AssertStoreScope"/> ilə ONSUZ DA rədd edilir. NULL qolunu saxlasaydıq, o,
    /// ölü kod olardı və guard bir gün silinsə cross-tenant oxu SÜKUTLA açılardı — filialın
    /// lövhəsində başqa şirkətin tapşırığı görünərdi.
    /// </para>
    ///
    /// <para>
    /// <b>Mağaza kəsimi massiv PARAMETRİDİR</b> (<c>SupabaseMonthlyReportFactsProvider</c> və
    /// <c>PostgresReportRecipientDirectory</c> ilə eyni naxış): <c>NULL</c> massiv →
    /// <see cref="StoreScopeCategory.AllStores"/>, yəni mağaza şərti yoxdur. BOŞ massiv
    /// «hamısı» DEYİL — <c>= ANY('{}')</c> heç bir sətir qaytarmır; <see cref="StoreScope"/>
    /// isə boş dəsti onsuz da qadağan edir, ona görə bu hal quruluş etibarilə yaranmır.
    /// </para>
    ///
    /// <para>
    /// <b><c>store_id IS NULL</c> (şəbəkə-səviyyəli tapşırıq) yalnız <c>AllStores</c>-a düşür:</b>
    /// <c>NULL = ANY(massiv)</c> nəticəsi <c>NULL</c>-dur, yəni <c>TRUE</c> deyil — port
    /// müqaviləsindəki fail-closed istiqamət SQL-in öz semantikasından gəlir, əlavə şərtdən yox.
    /// </para>
    /// </summary>
    private const string StoreScopeFilter = @"
        WHERE t.tenant_id = @t
          AND (@stores::uuid[] IS NULL OR t.store_id = ANY(@stores::uuid[]))";

    /// <summary>
    /// Lövhənin sırası: ƏVVƏL bağlanmamışlar (son tarixi ən tez keçən üstdə), SONRA tarixçə.
    /// <para>
    /// <b>Niyə hər iki variantda EYNİ ORDER BY:</b> «tarixçəni göstər» keçidi sırasını
    /// dəyişsəydi, menecerin baxdığı sətir ayağının altından sürüşərdi. Bağlanmamış-yalnız
    /// sorğuda birinci açar sabitdir (hamısı <c>TRUE</c>), yəni praktikada
    /// <c>ORDER BY t.deadline</c>-a bərabərdir.
    /// </para>
    /// <para>Status siyahısı <see cref="OutstandingStatusFilter"/>-dən TƏKRAR İSTİFADƏ olunur —
    /// iki yerdə yazılsaydı, biri dəyişəndə süzgəc və sıra bir-birinə zidd olardı.</para>
    /// </summary>
    private const string StoreBoardOrderBy = @"
        ORDER BY (" + OutstandingStatusFilter + @") DESC, t.deadline";

    /// <summary>Filial lövhəsi — yalnız BAĞLANMAMIŞ tapşırıqlar.</summary>
    internal static readonly string ListForStoreScopeOutstandingSql =
        SelectColumns + StoreScopeFilter + @"
          AND" + OutstandingStatusFilter + StoreBoardOrderBy;

    /// <summary>Filial lövhəsi — tarixçə DƏ daxil (təsdiqlənmiş/ləğv edilmiş sətirlər).</summary>
    internal static readonly string ListForStoreScopeHistorySql =
        SelectColumns + StoreScopeFilter + StoreBoardOrderBy;

    /// <summary>
    /// Təsdiq növbəsi. Sıra <c>submitted_at</c>-a görə ARTAN-dır: ƏN ÇOX gözləyən işçi ən
    /// üstdə olmalıdır — əks halda növbə «kim sonuncu göndərdi» prinsipi ilə işləyər və erkən
    /// sübut göndərmiş işçi son tarixini cavabsız itirər.
    /// <para>
    /// <c>COALESCE(t.submitted_at, t.created_at)</c>: <c>submitted_at</c> NULLABLE-dır və
    /// köhnə/miqrasiya sətrində boş ola bilər. <c>NULLS LAST</c> seçilmədi — belə sətir növbənin
    /// sonuna atılıb gözdən qaçardı; yaranma anı ilə sıralanması onu ən azı doğru yerdə saxlayır.
    /// </para>
    /// </summary>
    internal static readonly string ListAwaitingReviewSql =
        SelectColumns + StoreScopeFilter + @"
          AND t.status = 'EVIDENCE_SUBMITTED'
        ORDER BY COALESCE(t.submitted_at, t.created_at)";

    public async Task<TaskItem?> GetByIdAsync(Guid tenantId, Guid taskId, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE t.id = @id AND (@t::uuid IS NULL OR t.tenant_id = @t)",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = taskId;
        AddTenant(cmd, scope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadTask(r) : null;
    }

    /// <summary>
    /// İşçinin ÖZ açıq tapşırıqları — <c>idx_tasks_assignee (assignee_id, status)</c> indeksinin
    /// forması. Sıra <c>deadline</c>-a görədir: kart ilk sətirləri göstərir və işçinin ƏN TEZ
    /// itirəcəyi son tarix yuxarıda olmalıdır (cərimə kartındakı «ən tez bağlanan pəncərə»
    /// prinsipi ilə eyni).
    /// <para>
    /// <b>Mağaza süzgəci YOXDUR:</b> tapşırıq ŞƏXSƏ verilir — filial dəyişən işçi köhnə
    /// filialda aldığı tapşırığı görməkdə davam etməlidir.
    /// </para>
    /// <para>
    /// <b>DSN yoxdursa istisna atılır, boş siyahı QAYTARILMIR</b> (port müqaviləsi) —
    /// konfiqurasiya olunmamış bağlantı «tapşırığınız yoxdur» kimi görünərdi.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<TaskItem>> ListOpenForAssigneeAsync(
        TenantScope tenantScope, Guid assigneeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — tapşırıqlar oxuna bilmədi.");

        var list = new List<TaskItem>();
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(ListOpenForAssigneeSql, session.Connection);
        cmd.Parameters.Add("@assignee", NpgsqlDbType.Uuid).Value = assigneeId;
        AddTenant(cmd, tenantScope);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(ReadTask(r));
        return list;
    }

    /// <summary>Eskalasiya növbəsi — <c>escalated_at IS NULL</c> şərti sorğudadır ki, planlayıcı
    /// hər dövrdə eyni sətirləri gətirməsin; aqreqatdakı <c>NeedsEscalation</c> yoxlaması yenə
    /// qalır (iki qat müdafiə, Python ilə eyni).</summary>
    public async Task<IReadOnlyList<TaskItem>> ListOverdueUnescalatedAsync(
        Guid tenantId, DateTimeOffset now, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var list = new List<TaskItem>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + @" WHERE t.deadline < @now
                                 AND t.escalated_at IS NULL
                                 AND" + OutstandingStatusFilter + @"
                                 AND (@t::uuid IS NULL OR t.tenant_id = @t)
                               ORDER BY t.deadline", session.Connection);
        cmd.Parameters.Add("@now", NpgsqlDbType.TimestampTz).Value = now;
        AddTenant(cmd, scope);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(ReadTask(r));
        return list;
    }

    /// <summary>
    /// FİLİALIN tapşırıq lövhəsi — kəsim <see cref="StoreScope"/>-dadır və SQL-də tətbiq olunur.
    /// <para>
    /// <b>Süzgəc SQL-dədir, C#-da DEYİL:</b> tenant-in bütün tapşırıqlarını gətirib yaddaşda
    /// süzmək həm başqa filialın sətrini şəbəkədən keçirər, həm də böyük kirayəçidə lövhəni
    /// yavaşladardı. <c>store_id</c> indeksli sütundur.
    /// </para>
    /// <para>
    /// <b>DSN yoxdursa istisna atılır, boş siyahı QAYTARILMIR</b> — port müqaviləsi
    /// (<see cref="ITaskRepository.ListForStoreScopeAsync"/>): konfiqurasiya olunmamış bağlantı
    /// «filialda tapşırıq yoxdur» kimi görünərdi.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<TaskItem>> ListForStoreScopeAsync(
        StoreScope storeScope, bool outstandingOnly, CancellationToken ct = default)
    {
        AssertStoreScope(storeScope, "task.store_board");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — filialın tapşırıqları oxuna bilmədi.");

        var sql = outstandingOnly ? ListForStoreScopeOutstandingSql : ListForStoreScopeHistorySql;

        var list = new List<TaskItem>();
        await using var session = await src.OpenScopedAsync(storeScope.Tenant, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(sql, session.Connection);
        AddStoreScope(cmd, storeScope);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(ReadTask(r));
        return list;
    }

    /// <summary>
    /// TƏSDİQ GÖZLƏYƏN sübutlar (<c>status = EVIDENCE_SUBMITTED</c>) — icazə yoxlaması use
    /// case qatındadır, bu port yalnız <see cref="StoreScope"/> kəsimini tətbiq edir
    /// (<see cref="ITaskRepository.ListAwaitingReviewAsync"/>).
    /// </summary>
    public async Task<IReadOnlyList<TaskItem>> ListAwaitingReviewAsync(
        StoreScope storeScope, CancellationToken ct = default)
    {
        AssertStoreScope(storeScope, "task.review_queue");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — təsdiq növbəsi oxuna bilmədi.");

        var list = new List<TaskItem>();
        await using var session = await src.OpenScopedAsync(storeScope.Tenant, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(ListAwaitingReviewSql, session.Connection);
        AddStoreScope(cmd, storeScope);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(ReadTask(r));
        return list;
    }

    /// <summary>
    /// <c>INSERT ... ON CONFLICT (id) DO UPDATE</c>. <c>title</c>/<c>description</c>/
    /// <c>assignee_id</c>/<c>assigned_by</c>/<c>deadline</c> YENİLƏNMİR: tapşırığın MƏZMUNU
    /// verildiyi anın faktıdır — sonradan dəyişməsi «mənə başqa şey tapşırılmışdı» mübahisəsini
    /// mümkün edərdi və gecikmə hesablaması geriyə dönüb dəyişərdi.
    /// <para>
    /// <b>Sübutlar EYNİ tranzaksiyada <c>task_evidence</c>-ə yazılır</b> (2026-09-26). Əvvəl
    /// burada «yazılmır, sonra öz portunu alacaq» qərarı vardı — nəticədə canlı QA-da işçi
    /// sübut göndərdi, status «Təsdiq gözləyir»ə keçdi, yoxlayan isə «Sübut əlavə edilməyib»
    /// gördü və KOR-KORANƏ təsdiqlədi. Yükləyici uydurma deyil: sübutu yalnız icraçı göndərə
    /// bilir (<c>TaskWorkflowUseCase.SubmitEvidenceAsync</c> assignee yoxlaması), yəni
    /// <c>uploaded_by = assignee_id</c> faktdır; <c>uploaded_at</c> isə DB defoltu
    /// <c>now()</c>-dur — client vaxtı qəbul edilmir (TIME-1). Ətraflı:
    /// <see cref="SyncEvidenceAsync"/>.
    /// </para>
    /// </summary>
    public async Task SaveAsync(TaskItem task, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        var scope = Wave3ScopeHelper.ToScope(task.TenantId);
        AssertTenantScope(scope);
        AssertTenantMatch(scope, task.TenantId, "task.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — tapşırıq yazıla bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        // Tapşırıq sətri və sübutlar BİR tranzaksiyada: status «sübut göndərildi» olub
        // sübut sətri yazılmasa, yoxlayan yenə boş siyahıya baxıb təsdiqləyərdi.
        await using var tx = await session.Connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.tasks
                (id, tenant_id, store_id, title, description, assignee_id, assigned_by,
                 deadline, status, completed_at, reviewed_by, reviewed_at, reject_reason,
                 escalated_at, created_at, updated_at, source, priority, requires_evidence,
                 submitted_at, cancelled_at)
            VALUES
                (@id, @t, @store, @title, @desc, @assignee, @assignedBy,
                 @deadline, @status::kompasos.task_status, @completedAt, @reviewedBy, @reviewedAt,
                 @rejectReason, @escalatedAt, @createdAt, now(), @source, @priority,
                 @requiresEvidence, @submittedAt, @cancelledAt)
            ON CONFLICT (id) DO UPDATE SET
                status            = EXCLUDED.status,
                completed_at      = EXCLUDED.completed_at,
                reviewed_by       = EXCLUDED.reviewed_by,
                reviewed_at       = EXCLUDED.reviewed_at,
                reject_reason     = EXCLUDED.reject_reason,
                escalated_at      = EXCLUDED.escalated_at,
                submitted_at      = EXCLUDED.submitted_at,
                cancelled_at      = EXCLUDED.cancelled_at,
                priority          = EXCLUDED.priority,
                requires_evidence = EXCLUDED.requires_evidence,
                updated_at        = now()", session.Connection, tx);

        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = task.Id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = task.TenantId;
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = (object?)task.StoreId ?? DBNull.Value;
        cmd.Parameters.Add("@title", NpgsqlDbType.Text).Value = task.Title;
        cmd.Parameters.Add("@desc", NpgsqlDbType.Text).Value = task.Description;
        cmd.Parameters.Add("@assignee", NpgsqlDbType.Uuid).Value = task.AssigneeId;
        cmd.Parameters.Add("@assignedBy", NpgsqlDbType.Uuid).Value = task.AssignedBy;
        cmd.Parameters.Add("@deadline", NpgsqlDbType.TimestampTz).Value = task.Deadline;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(task.Status);
        cmd.Parameters.Add("@completedAt", NpgsqlDbType.TimestampTz).Value = (object?)task.CompletedAt ?? DBNull.Value;
        cmd.Parameters.Add("@reviewedBy", NpgsqlDbType.Uuid).Value = (object?)task.ReviewedBy ?? DBNull.Value;
        cmd.Parameters.Add("@reviewedAt", NpgsqlDbType.TimestampTz).Value = (object?)task.ReviewedAt ?? DBNull.Value;
        cmd.Parameters.Add("@rejectReason", NpgsqlDbType.Text).Value = (object?)task.RejectionReason ?? DBNull.Value;
        cmd.Parameters.Add("@escalatedAt", NpgsqlDbType.TimestampTz).Value = (object?)task.EscalatedAt ?? DBNull.Value;
        cmd.Parameters.Add("@createdAt", NpgsqlDbType.TimestampTz).Value = task.CreatedAt;
        cmd.Parameters.Add("@source", NpgsqlDbType.Text).Value = SourceToDb(task.Source);
        cmd.Parameters.Add("@priority", NpgsqlDbType.Text).Value = PriorityToDb(task.Priority);
        cmd.Parameters.Add("@requiresEvidence", NpgsqlDbType.Boolean).Value = task.RequiresEvidence;
        cmd.Parameters.Add("@submittedAt", NpgsqlDbType.TimestampTz).Value = (object?)task.SubmittedAt ?? DBNull.Value;
        cmd.Parameters.Add("@cancelledAt", NpgsqlDbType.TimestampTz).Value = (object?)task.CancelledAt ?? DBNull.Value;

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await SyncEvidenceAsync(session.Connection, tx, task, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Cari cəhdin dəstində OLMAYAN sübutlar silinir (rədddən sonra yeni cəhd
    /// dəsti əvəz edir — aqreqatın <c>SubmitEvidence</c> semantikası).</summary>
    internal const string DeleteStaleEvidenceSql = @"
            DELETE FROM kompasos.task_evidence ev
             WHERE ev.task_id = @taskId
               AND NOT (ev.file_url = ANY(@urls))";

    /// <summary>Yeni sübutlar əlavə olunur; artıq yazılmış eyni sətir təkrarlanmır.
    /// <c>uploaded_at</c> yazılmır — DB defoltu <c>now()</c> (server vaxtı).</summary>
    internal const string InsertNewEvidenceSql = @"
            INSERT INTO kompasos.task_evidence (task_id, file_url, uploaded_by)
            SELECT @taskId, u.url, @uploadedBy
              FROM unnest(@urls) WITH ORDINALITY AS u(url, ord)
             WHERE NOT EXISTS (SELECT 1 FROM kompasos.task_evidence ev
                                WHERE ev.task_id = @taskId AND ev.file_url = u.url)
             ORDER BY u.ord";

    /// <summary>
    /// Sübut dəstini bazaya köçürür — YALNIZ <see cref="TaskStatus.EvidenceSubmitted"/>
    /// vəziyyətində.
    /// <para>
    /// <b>Niyə yalnız o an:</b> sübut dəsti yalnız göndəriş anında dəyişir. Digər
    /// vəziyyətlərdə (təsdiq, rədd, eskalasiya) sinxronlaşdırma heç nə qazandırmır, amma
    /// aqreqatı sübutsuz oxuyan hansısa gələcək yol boş siyahı ilə saxlasaydı, DELETE
    /// göndərilmiş sübutu SİLƏRDİ. Pəncərəni daraltmaq həmin riski bağlayır.
    /// </para>
    /// </summary>
    private static async Task SyncEvidenceAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, TaskItem task, CancellationToken ct)
    {
        if (task.Status != TaskStatus.EvidenceSubmitted) return;

        var urls = task.EvidenceUrls.ToArray();

        await using (var del = new NpgsqlCommand(DeleteStaleEvidenceSql, conn, tx))
        {
            del.Parameters.Add("@taskId", NpgsqlDbType.Uuid).Value = task.Id;
            del.Parameters.Add("@urls", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = urls;
            await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        if (urls.Length == 0) return;

        await using var ins = new NpgsqlCommand(InsertNewEvidenceSql, conn, tx);
        ins.Parameters.Add("@taskId", NpgsqlDbType.Uuid).Value = task.Id;
        ins.Parameters.Add("@uploadedBy", NpgsqlDbType.Uuid).Value = task.AssigneeId;
        ins.Parameters.Add("@urls", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = urls;
        await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;

    /// <summary>
    /// <see cref="StoreScope"/> ilə oxuyan sorğuların giriş qapısı.
    /// <para>
    /// <b>Root scope FAIL-CLOSED rədd edilir</b> — bu faylın <see cref="ListOpenForAssigneeAsync"/>
    /// kimi metodlarından FƏRQLİ olaraq. Səbəb: onlar sətri BİR şəxsə/BİR kirayəçiyə bağlayır,
    /// bu ikisi isə LÖVHƏ qurur — <c>AllStores</c> + Root birləşməsi «bütün şirkətlərin bütün
    /// tapşırıqları bir siyahıda» demək olardı və lövhəyə baxan adam sızmanın baş verdiyini
    /// heç vaxt bilməzdi (<c>MonthlyReportScope.AssertNotRoot</c> ilə eyni əsaslandırma).
    /// </para>
    /// <para>
    /// Root sessiyada şirkət hələ seçilməyibsə <c>ICurrentActorContext.CurrentScope</c> məhz
    /// <see cref="TenantScope.Root"/> qaytarır — yəni bu istisna «əvvəlcə şirkəti seç»
    /// vəziyyətinin görünən formasıdır, sükutla boş lövhə DEYİL.
    /// </para>
    /// </summary>
    private static void AssertStoreScope(StoreScope storeScope, string operation)
    {
        if (storeScope is null) throw new ArgumentNullException(nameof(storeScope));
        AssertTenantScope(storeScope.Tenant);

        if (storeScope.Tenant.IsRoot)
            throw new InvalidOperationException(
                $"Root (cross-tenant) scope ilə tapşırıq siyahısı oxuna bilməz ({operation}) — " +
                "lövhə BİR şirkətin sənədidir. Root sessiyada əvvəlcə şirkət seçilməlidir.");
    }

    /// <summary>Tenant + mağaza parametrləri — hər iki lövhə sorğusu üçün ORTAQ.
    /// <c>NULL</c> massiv = <c>AllStores</c> (mağaza şərti yoxdur); boş massiv
    /// <see cref="StoreScope"/> tərəfindən onsuz da qadağandır (bax <see cref="StoreScopeFilter"/>).
    /// <para><c>internal</c>-dır ki, «boş massiv «hamısı» DEYİL» müqaviləsi canlı DB olmadan
    /// testlənə bilsin (<c>StoreTaskPortsSqlShapeTests</c>).</para></summary>
    internal static void AddStoreScope(NpgsqlCommand cmd, StoreScope storeScope)
    {
        // Root yuxarıda rədd edildi — burada həmişə real kirayəçi UUID-si var.
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = storeScope.Tenant.TenantId;
        cmd.Parameters.Add("@stores", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value =
            storeScope.Category == StoreScopeCategory.AllStores
                ? DBNull.Value
                : storeScope.StoreIds.ToArray();
    }

    private static TaskItem ReadTask(NpgsqlDataReader r) =>
        TaskItem.Reconstitute(
            taskId: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            title: r.GetString(3),
            description: r.IsDBNull(4) ? string.Empty : r.GetString(4),
            assigneeId: r.GetGuid(5),
            assignedBy: r.GetGuid(6),
            deadline: r.GetFieldValue<DateTimeOffset>(7).ToUniversalTime(),
            createdAt: r.GetFieldValue<DateTimeOffset>(14).ToUniversalTime(),
            priority: PriorityFromDb(r.GetString(16)),
            storeId: r.IsDBNull(2) ? null : r.GetGuid(2),
            requiresEvidence: r.GetBoolean(17),
            source: SourceFromDb(r.GetString(15)),
            status: StatusFromDb(r.GetString(8)),
            evidenceUrls: r.GetFieldValue<string[]>(20),
            submittedAt: r.IsDBNull(18) ? null : r.GetFieldValue<DateTimeOffset>(18).ToUniversalTime(),
            reviewedBy: r.IsDBNull(10) ? null : r.GetGuid(10),
            reviewedAt: r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11).ToUniversalTime(),
            rejectionReason: r.IsDBNull(12) ? null : r.GetString(12),
            completedAt: r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9).ToUniversalTime(),
            cancelledAt: r.IsDBNull(19) ? null : r.GetFieldValue<DateTimeOffset>(19).ToUniversalTime(),
            escalatedAt: r.IsDBNull(13) ? null : r.GetFieldValue<DateTimeOffset>(13).ToUniversalTime());

    private static string StatusToDb(TaskStatus s) => s switch
    {
        TaskStatus.Open => "OPEN",
        TaskStatus.EvidenceSubmitted => "EVIDENCE_SUBMITTED",
        TaskStatus.Approved => "APPROVED",
        TaskStatus.Rejected => "REJECTED",
        TaskStatus.Overdue => "OVERDUE",
        TaskStatus.Cancelled => "CANCELLED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum tapşırıq statusu."),
    };

    private static TaskStatus StatusFromDb(string s) => s switch
    {
        "OPEN" => TaskStatus.Open,
        "EVIDENCE_SUBMITTED" => TaskStatus.EvidenceSubmitted,
        "APPROVED" => TaskStatus.Approved,
        "REJECTED" => TaskStatus.Rejected,
        "OVERDUE" => TaskStatus.Overdue,
        "CANCELLED" => TaskStatus.Cancelled,
        _ => throw new NotSupportedException($"Naməlum tapşırıq statusu DB-dən gəldi: {s}"),
    };

    private static string PriorityToDb(TaskPriority p) => p switch
    {
        TaskPriority.Low => "LOW",
        TaskPriority.Normal => "NORMAL",
        TaskPriority.High => "HIGH",
        _ => throw new ArgumentOutOfRangeException(nameof(p), p, "Naməlum tapşırıq prioriteti."),
    };

    private static TaskPriority PriorityFromDb(string p) => p switch
    {
        "LOW" => TaskPriority.Low,
        "NORMAL" => TaskPriority.Normal,
        "HIGH" => TaskPriority.High,
        _ => throw new NotSupportedException($"Naməlum tapşırıq prioriteti DB-dən gəldi: {p}"),
    };

    private static string SourceToDb(TaskSource s) => s switch
    {
        TaskSource.Assigned => "ASSIGNED",
        TaskSource.EmployeeSelfCorrection => "EMPLOYEE_SELF_CORRECTION",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum tapşırıq mənbəyi."),
    };

    private static TaskSource SourceFromDb(string s) => s switch
    {
        "ASSIGNED" => TaskSource.Assigned,
        "EMPLOYEE_SELF_CORRECTION" => TaskSource.EmployeeSelfCorrection,
        _ => throw new NotSupportedException($"Naməlum tapşırıq mənbəyi DB-dən gəldi: {s}"),
    };
}
