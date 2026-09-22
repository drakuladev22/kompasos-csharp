using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using TaskEntity = KompasOS.Core.Domain.Tasks.TaskItem;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.Tasks;

/// <summary>
/// SPEC bölmə 6 — Tapşırıq axını (Python <c>task_workflow.py</c> köçürməsi).
/// <para>
/// <b>İki ayrı səlahiyyət (can_assign_tasks vs can_approve_task_evidence):</b> tapşırığı verən
/// öz sübutunu təsdiqləyə bilməz. Aqreqat <see cref="TaskItem.Approve"/>/<see cref="TaskItem.Reject"/>
/// self-review yoxlamasını daşıyır.
/// </para>
/// <para>
/// <b>Self-correction (v2 Faza 4.2):</b> <see cref="TaskSource.EmployeeSelfCorrection"/>-də
/// assignee=assignedBy — həmin qadağa hər iki halda işə düşür.
/// </para>
///
/// <para>
/// <b>SƏLAHİYYƏT QAPISI BƏRPA EDİLDİ (əvvəl ÜMUMİYYƏTLƏ YOX İDİ).</b> Python-da
/// <c>assign()</c> <c>can_assign_tasks</c>, <c>approve()</c>/<c>reject()</c> isə
/// <c>can_approve_task_evidence</c> tələb edirdi (<c>task_workflow.py</c> <c>_require</c>).
/// C# köçürməsində bu yoxlamalar itmişdi: sinifə <see cref="IPermissionService"/> heç inject
/// belə edilmirdi, yəni tapşırıq yaratmaq və sübut təsdiqləmək use case-ə çata bilən HƏR KƏSƏ
/// açıq idi. UI-da təkrar yoxlama «görmək = səlahiyyət» üçündür — ƏSL qapı buradadır.
/// </para>
///
/// <para>
/// <b>Fərdi GRANT/DENY nəzərə alınır.</b> <see cref="IPermissionService.HasPermissionAsync(TenantScope, Guid, string, CancellationToken)"/>
/// canlı <c>kompasos.v_effective_permissions</c> görünüşünü oxuyur — yəni DENY &gt; GRANT &gt;
/// rol-defoltu ardıcıllığı BAZADA həll olunur. <see cref="PermissionCatalog.DefaultsByRole"/>
/// ilə yoxlamaq YANLIŞ olardı: o, yalnız rol defoltudur və Root-un verdiyi fərdi grant-ı
/// («root tərəfindən verilən permission» tələbinin özünü) görmür, fərdi DENY-ı isə tətbiq etmir.
/// </para>
/// </summary>
public sealed class TaskWorkflowUseCase
{
    private readonly ITaskRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;
    private readonly IPermissionService _permissions;
    private readonly IEmployeeDirectory _directory;

    /// <summary>Tapşırıq YARATMA səlahiyyəti — Python <c>ASSIGN_TASKS_FLAG</c>.</summary>
    private static readonly string AssignKey = PermissionCatalog.DbKey(Permission.CanAssignTasks);

    /// <summary>Sübut TƏSDİQ/RƏDD səlahiyyəti — Python <c>APPROVE_EVIDENCE_FLAG</c>.</summary>
    private static readonly string ApproveKey = PermissionCatalog.DbKey(Permission.CanApproveTaskEvidence);

    /// <summary>
    /// FİLİALIN tapşırıq lövhəsinə (başqasının tapşırıqlarına) BAXMA səlahiyyəti.
    /// <para>
    /// <b>Niyə <see cref="Permission.CanViewEmployeeReports"/>:</b> kataloqda «tapşırıqlara bax»
    /// adlı bayraq YOXDUR və uydurulmur (canlı <c>permission_flags</c> dəqiq 64 sətirdir).
    /// Mövcudlar arasında mənası «BAŞQA işçilərin iş nəticəsini oxu» olan yeganə bayraq budur,
    /// və onun defolt rol dəsti tam lazım olan sərhəddir: Root/CEO/Admin/HR_Admin/Mağaza
    /// Meneceri — Satıcı və Kamera Operatoru XARİCDƏ. Root onu fərdi grant ilə istədiyinə verir.
    /// </para>
    /// </summary>
    private static readonly string StoreBoardKey = PermissionCatalog.DbKey(Permission.CanViewEmployeeReports);

    /// <param name="permissions">
    /// Səlahiyyət qapısı. Fərdi override-lar da daxil olmaqla EFFEKTİV icazəni qaytarır.
    /// </param>
    /// <param name="directory">
    /// «Filiala tapşırıq» axınında filialın məsul menecerini tapmaq üçün
    /// (<see cref="IEmployeeDirectory.ListActiveByStoreAsync"/>).
    /// </param>
    public TaskWorkflowUseCase(
        ITaskRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit,
        IPermissionService permissions, IEmployeeDirectory directory)
    {
        _repo = repo ?? throw new ArgumentNullException(nameof(repo));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));
    }

    // ─────────────────────────── ASSIGN ─────────────────────────── //

    /// <summary>
    /// KONKRET ŞƏXSƏ tapşırıq təyin edir. Səlahiyyət: <c>can_assign_tasks</c>.
    /// <para>
    /// <b><c>storeId = null</c> QAÇIŞ YOLU BAĞLANDI.</b> Əvvəl scope yoxlaması yalnız
    /// <c>storeId</c> verildikdə işə düşürdü və şərh «null → şəbəkə tapşırığıdır, HR/Root
    /// onsuz da AllStores olur» deyirdi. Bu, FƏRZİYYƏ idi, yoxlama deyil: filial meneceri
    /// (<see cref="StoreScopeCategory.ForStores"/>) <c>storeId: null</c> ötürməklə mağaza
    /// sərhədini tamamilə yan keçib kirayəçinin İSTƏNİLƏN işçisinə tapşırıq yaza bilirdi.
    /// İndi fərziyyə yoxlama ilə əvəz olunub: mağaza-kəsimli aktor üçün <c>storeId</c>
    /// MƏCBURİDİR (<see cref="RequireStore"/>).
    /// </para>
    /// </summary>
    public async Task<TaskWorkflowResult> AssignAsync(
        StoreScope actorStoreScope,
        Guid tenantId, string title, Guid assigneeId, Guid assignedBy,
        DateTimeOffset deadline,
        string description = "", TaskPriority priority = TaskPriority.Normal,
        Guid? storeId = null, bool requiresEvidence = true,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        const string operation = "task.assign";

        actorStoreScope.Tenant.Assert(tenantId, operation);
        RequireStore(actorStoreScope, storeId, operation);

        if (!await AllowedAsync(actorStoreScope, tenantId, assignedBy, AssignKey, "task.assign.denied", ct)
                .ConfigureAwait(false))
            return new TaskWorkflowResult(TaskWorkflowOutcome.PermissionDenied, null);

        return await AssignInternalAsync(tenantId, title, assigneeId, assignedBy, deadline,
            description, priority, storeId, requiresEvidence, TaskSource.Assigned, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// FİLİALA tapşırıq — seçilən filialın MENECERİNƏ yazılır, <c>store_id</c> doldurulur.
    ///
    /// <para>
    /// <b>Niyə bir sətir, hər işçiyə bir sətir DEYİL:</b> canlı sxemdə
    /// <c>kompasos.tasks.assignee_id</c> <c>NOT NULL</c>-dur — tapşırığın həmişə BİR cavabdehi
    /// var. Filialın hər işçisinə ayrı sətir yazmaq bir göstərişi N sübut axınına bölər və
    /// «bu iş görülübmü?» sualını cavabsız qoyar (5 nəfərdən 3-ü təsdiq etdi — bitdi, ya yox?).
    /// Üstəlik sxemdə dəstəni birləşdirən sütun (<c>batch_id</c>/<c>parent_task_id</c>) YOXDUR,
    /// yəni «hamısını ləğv et» ifadə oluna bilməzdi.
    /// </para>
    ///
    /// <para>
    /// <b>Məsul şəxsin MƏNBƏYİ: <c>positions.role = STORE_MANAGER</c> + <c>employees.store_id</c>
    /// — <c>stores.technical_contact_employee_id</c> DEYİL.</b> Həmin sütun Python-da yalnız
    /// APARAT nasazlığı bildirişinin alıcısıdır (<c>composition.py::_job_hardware_health_check</c>
    /// — disk/RAM xəbərdarlığı): o, filialın texniki əlaqə şəxsidir, iş üzrə məsulu deyil.
    /// Diskə baxan adam çox vaxt İT işçisidir; ona filialın iş tapşırığını yazmaq audit izini
    /// yalanlayardı.
    /// </para>
    ///
    /// <para>
    /// <b>Menecer tapılmasa TƏXMİNİ ADAM SEÇİLMİR</b> — <see cref="TaskWorkflowOutcome.StoreManagerMissing"/>
    /// qayıdır. İki menecer varsa <see cref="TaskWorkflowOutcome.StoreManagerAmbiguous"/>:
    /// «hansı biri?» sualını kod deyil, insan cavablandırmalıdır (UI o zaman adlı təyinata —
    /// <see cref="AssignAsync"/>-ə keçir).
    /// </para>
    /// </summary>
    public async Task<TaskWorkflowResult> AssignToStoreAsync(
        StoreScope actorStoreScope,
        Guid tenantId, string title, Guid storeId, Guid assignedBy,
        DateTimeOffset deadline,
        string description = "", TaskPriority priority = TaskPriority.Normal,
        bool requiresEvidence = true,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        const string operation = "task.assign_to_store";

        actorStoreScope.Tenant.Assert(tenantId, operation);
        if (storeId == Guid.Empty)
            throw new ArgumentException("Filial seçilməlidir — boş store ID qəbul edilmir.", nameof(storeId));
        actorStoreScope.Assert(storeId, operation);

        if (!await AllowedAsync(actorStoreScope, tenantId, assignedBy, AssignKey, "task.assign_to_store.denied", ct)
                .ConfigureAwait(false))
            return new TaskWorkflowResult(TaskWorkflowOutcome.PermissionDenied, null);

        var auditScope = TenantScope.Create(tenantId);
        var (managerId, resolution) = await ResolveStoreManagerAsync(actorStoreScope, storeId, ct)
            .ConfigureAwait(false);
        if (managerId is not Guid manager)
        {
            await _audit.WriteAsync(
                resolution == TaskWorkflowOutcome.StoreManagerMissing
                    ? "task.assign_to_store.no_manager"
                    : "task.assign_to_store.ambiguous_manager",
                assignedBy, auditScope, ct).ConfigureAwait(false);
            return new TaskWorkflowResult(resolution, null);
        }

        return await AssignInternalAsync(tenantId, title, manager, assignedBy, deadline,
            description, priority, storeId, requiresEvidence, TaskSource.Assigned, ct).ConfigureAwait(false);
    }

    private async Task<TaskWorkflowResult> AssignInternalAsync(
        Guid tenantId, string title, Guid assigneeId, Guid assignedBy,
        DateTimeOffset deadline,
        string description, TaskPriority priority,
        Guid? storeId, bool requiresEvidence, TaskSource source,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TaskWorkflowResult(TaskWorkflowOutcome.UntrustedClock, null);

        TaskEntity task;
        try
        {
            task = new TaskEntity(
                taskId: Guid.NewGuid(), tenantId: tenantId, title: title,
                assigneeId: assigneeId, assignedBy: assignedBy,
                deadline: deadline, createdAt: now,
                description: description, priority: priority,
                storeId: storeId, requiresEvidence: requiresEvidence,
                source: source);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("task.assign.invalid", assignedBy, auditScope, ct).ConfigureAwait(false);
            return new TaskWorkflowResult(TaskWorkflowOutcome.InvalidInput, null);
        }

        await _repo.SaveAsync(task, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(task.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("task.assign.created", assignedBy, auditScope, ct).ConfigureAwait(false);
        return new TaskWorkflowResult(TaskWorkflowOutcome.Ok, task);
    }

    /// <summary>
    /// v2 Faza 4.2 — işçi ÖZÜ üçün self-correction tapşırığı yaradır.
    /// <para>
    /// <b><c>can_assign_tasks</c> TƏLƏB OLUNMUR</b> (Python-un açıq qərarı): bu, «kiməsə iş
    /// vermək» deyil, işçinin öz uyğunsuzluğunu bildirməsidir. Flag tələb etsəydik, həmin
    /// flag-i daşımayan hər işçi — yəni demək olar hamısı — bu yolu ÜMUMİYYƏTLƏ işlədə bilməzdi.
    /// Anti-fraud sərhədi başqa yerdədir: <c>assignee = assignedBy</c> olduğu üçün
    /// <see cref="TaskItem.Approve"/>-un self-review qadağası sorğunu YALNIZ BAŞQA birinin
    /// qapatmasına imkan verir.
    /// </para>
    /// <para>
    /// <b><c>storeId</c> əlavə edildi</b> — Python <c>store_id=actor.store_id</c> yazırdı, C#
    /// köçürməsi isə həmişə <c>null</c> qoyurdu. Nəticə: öz-düzəliş sorğusu heç bir filiala
    /// bağlanmırdı və <see cref="ListAwaitingReviewAsync"/> mağaza kəsimində filial menecerinə
    /// GÖRÜNMÜRDÜ — işçi sorğu göndərir, onu qapada biləcək ən yaxın adam isə xəbər tutmurdu.
    /// </para>
    /// </summary>
    public async Task<TaskWorkflowResult> RequestSelfCorrectionAsync(
        StoreScope actorStoreScope,
        Guid tenantId, string title, Guid employeeId, DateTimeOffset deadline,
        Guid? storeId = null,
        string description = "",
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        const string operation = "task.self_correction";

        actorStoreScope.Tenant.Assert(tenantId, operation);
        if (storeId is Guid sid)
            actorStoreScope.Assert(sid, operation);

        var auditScope = TenantScope.Create(tenantId);
        var result = await AssignInternalAsync(
            tenantId, title, employeeId, employeeId, deadline,
            description, TaskPriority.Normal, storeId,
            requiresEvidence: true, TaskSource.EmployeeSelfCorrection, ct).ConfigureAwait(false);

        if (result.Outcome == TaskWorkflowOutcome.Ok)
            await _audit.WriteAsync("task.self_correction.created", employeeId, auditScope, ct)
                .ConfigureAwait(false);
        return result;
    }

    // ─────────────────────────── SUBMIT EVIDENCE ─────────────────────────── //

    /// <summary>
    /// Sübut faylı təhkim edir.
    /// <para>
    /// <b>Səlahiyyət flag-i YOXDUR, SAHİBLİK var</b> (Python-un açıq qərarı): tapşırıq kimə
    /// verilibsə, onu yalnız o bağlaya bilər. Flag ilə qorunsaydı, hər işçidə «tapşırıq
    /// bağlamaq» flag-i olardı və bir işçi digərinin tapşırığını bağlaya bilərdi.
    /// </para>
    /// </summary>
    public async Task<TaskWorkflowResult> SubmitEvidenceAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid taskId, Guid assigneeId,
        IEnumerable<string> evidenceUrls,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        const string operation = "task.submit_evidence";
        actorStoreScope.Tenant.Assert(tenantId, operation);

        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır.
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TaskWorkflowResult(TaskWorkflowOutcome.UntrustedClock, null);

        var task = await _repo.GetByIdAsync(tenantId, taskId, ct).ConfigureAwait(false);
        if (task is null) return new TaskWorkflowResult(TaskWorkflowOutcome.NotFound, null);
        if (task.StoreId is Guid sid)
            actorStoreScope.Assert(sid, operation);

        if (task.AssigneeId != assigneeId)
        {
            await _audit.WriteAsync("task.submit.wrong_assignee", assigneeId, auditScope, ct).ConfigureAwait(false);
            return new TaskWorkflowResult(TaskWorkflowOutcome.Unauthorized, task);
        }

        try { task.SubmitEvidence(evidenceUrls, now); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("task.submit.invalid_state", assigneeId, auditScope, ct).ConfigureAwait(false);
            return new TaskWorkflowResult(TaskWorkflowOutcome.InvalidState, task);
        }

        await _repo.SaveAsync(task, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(task.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("task.submit.recorded", assigneeId, auditScope, ct).ConfigureAwait(false);
        return new TaskWorkflowResult(TaskWorkflowOutcome.Ok, task);
    }

    // ─────────────────────────── APPROVE / REJECT ─────────────────────────── //

    /// <summary>Sübutu təsdiqləyir. Səlahiyyət: <c>can_approve_task_evidence</c>.</summary>
    public async Task<TaskWorkflowResult> ApproveEvidenceAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid taskId, Guid reviewerId,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        const string operation = "task.approve_evidence";
        actorStoreScope.Tenant.Assert(tenantId, operation);

        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TaskWorkflowResult(TaskWorkflowOutcome.UntrustedClock, null);

        var task = await _repo.GetByIdAsync(tenantId, taskId, ct).ConfigureAwait(false);
        if (task is null) return new TaskWorkflowResult(TaskWorkflowOutcome.NotFound, null);
        if (task.StoreId is Guid sid)
            actorStoreScope.Assert(sid, operation);

        if (!await AllowedAsync(actorStoreScope, tenantId, reviewerId, ApproveKey, "task.approve.denied", ct)
                .ConfigureAwait(false))
            return new TaskWorkflowResult(TaskWorkflowOutcome.PermissionDenied, task);

        try { task.Approve(reviewerId, now); }
        catch (InvalidOperationException)
        {
            // Self-review qadağası VƏ ya EvidenceSubmitted deyilsə.
            await _audit.WriteAsync("task.approve.invalid_or_self", reviewerId, auditScope, ct).ConfigureAwait(false);
            return new TaskWorkflowResult(TaskWorkflowOutcome.InvalidState, task);
        }

        await _repo.SaveAsync(task, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(task.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("task.approve.granted", reviewerId, auditScope, ct).ConfigureAwait(false);
        return new TaskWorkflowResult(TaskWorkflowOutcome.Ok, task);
    }

    /// <summary>Sübutu rədd edir. Səlahiyyət: <c>can_approve_task_evidence</c>.</summary>
    public async Task<TaskWorkflowResult> RejectEvidenceAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid taskId, Guid reviewerId, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        const string operation = "task.reject_evidence";
        actorStoreScope.Tenant.Assert(tenantId, operation);

        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TaskWorkflowResult(TaskWorkflowOutcome.UntrustedClock, null);

        var task = await _repo.GetByIdAsync(tenantId, taskId, ct).ConfigureAwait(false);
        if (task is null) return new TaskWorkflowResult(TaskWorkflowOutcome.NotFound, null);
        if (task.StoreId is Guid sid)
            actorStoreScope.Assert(sid, operation);

        if (!await AllowedAsync(actorStoreScope, tenantId, reviewerId, ApproveKey, "task.reject.denied", ct)
                .ConfigureAwait(false))
            return new TaskWorkflowResult(TaskWorkflowOutcome.PermissionDenied, task);

        try { task.Reject(reviewerId, now, reason); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("task.reject.invalid_or_self", reviewerId, auditScope, ct).ConfigureAwait(false);
            return new TaskWorkflowResult(TaskWorkflowOutcome.InvalidState, task);
        }

        await _repo.SaveAsync(task, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(task.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("task.reject.recorded", reviewerId, auditScope, ct).ConfigureAwait(false);
        return new TaskWorkflowResult(TaskWorkflowOutcome.Ok, task);
    }

    // ─────────────────────────── OXU: «KİMLƏR GÖRSÜN» ─────────────────────────── //

    /// <summary>
    /// İŞÇİNİN ÖZ bağlanmamış tapşırıqları. <b>ÖZ siyahısı üçün səlahiyyət bayrağı YOXDUR —
    /// və olmamalıdır:</b> süzgəc <c>assignee_id = özü</c>-dür, yəni işçi yalnız ona
    /// verilmiş işi görür. Bayraq tələb etsəydik, flag-siz işçi öz tapşırığını görə bilməzdi.
    /// </summary>
    /// <param name="actorStoreScope">
    /// AKTORUN FİLİAL ƏHATƏSİ. <b>Niyə <c>TenantScope</c> YETMİR (QA ilə ölçüldü,
    /// 2026-09-22):</b> aktor hədəfdən fərqli olanda qapı kimi yalnız
    /// <c>can_view_employee_reports</c> yoxlanılırdı — həmin bayraq isə defolt olaraq HƏR
    /// mağaza menecerindədir (<see cref="PermissionCatalog"/>). Sorğu tenant səviyyəsində
    /// olduğundan A filialının meneceri B filialının satıcısının şəxsi siyahısını oxuyurdu;
    /// real bazada <b>8 sətir</b> qayıtdı. Bayraq «hesabata baxa bilər» deməkdir, «bütün
    /// şəbəkəni görə bilər» demək DEYİL — sərhəd filialdır.
    /// </param>
    /// <param name="actorId">SORĞUNU EDƏN.</param>
    /// <param name="employeeId">Siyahısı istənilən işçi.</param>
    public async Task<TaskQueryResult> ListMyOpenTasksAsync(
        StoreScope actorStoreScope, Guid actorId, Guid employeeId, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        // ÖZ siyahısı — bayraqsız və filial süzgəcsiz: işçi öz işini harada olursa olsun görür.
        if (actorId == employeeId)
        {
            var own = await _repo
                .ListOpenForAssigneeAsync(actorStoreScope.Tenant, employeeId, ct)
                .ConfigureAwait(false);
            return new TaskQueryResult(TaskWorkflowOutcome.Ok, own);
        }

        var granted = await _permissions
            .HasPermissionAsync(actorStoreScope.Tenant, actorId, StoreBoardKey, ct)
            .ConfigureAwait(false);

        if (!granted)
        {
            await _audit.WriteAsync("task.my_list.denied_foreign", actorId, actorStoreScope.Tenant, ct)
                .ConfigureAwait(false);
            return TaskQueryResult.Denied;
        }

        // BAŞQASININ siyahısı YALNIZ aktorun filial əhatəsindən oxunur.
        //
        // Süzgəc burada, yaddaşda deyil, SORĞUDA tətbiq olunur: `ListForStoreScopeAsync`
        // artıq filial sərhədini SQL-də qoyan yeganə sübut olunmuş yoldur (eyni port filial
        // lövhəsini də qidalandırır). Ayrı bir «tenant oxu + sonra süzgəc» variantı yad
        // sətirləri əvvəl BAZADAN çıxarardı — RLS baxımından fərq yaradır və növbəti
        // dəyişiklikdə süzgəcin unudulması yenidən sızmaya çevrilərdi.
        var scoped = await _repo
            .ListForStoreScopeAsync(actorStoreScope, outstandingOnly: true, ct)
            .ConfigureAwait(false);

        var forEmployee = scoped.Where(t => t.AssigneeId == employeeId).ToList();
        return new TaskQueryResult(TaskWorkflowOutcome.Ok, forEmployee);
    }


    /// <summary>
    /// FİLİALIN tapşırıq lövhəsi — BAŞQALARININ tapşırıqları da daxil.
    /// <b>İKİ qat: <see cref="StoreScope"/> HANSI filialı, <c>can_view_employee_reports</c> isə
    /// ÜMUMİYYƏTLƏ başqasının işini görüb-görməməyi müəyyən edir.</b>
    ///
    /// <para>
    /// <b>Niyə tək <see cref="StoreScope"/> YETMİR (aşkarlanmış sızma):</b> login-də
    /// (<c>LoginViewModel</c>) Satıcı və Kamera Operatoru <see cref="StoreScope.SingleStore"/>,
    /// Mağaza Meneceri isə <see cref="StoreScope.ForStores"/> alır — HƏR ÜÇÜ mağaza-kəsimlidir.
    /// Kəsim tək qapı olsaydı, adi satıcı öz filialının BÜTÜN tapşırıq lövhəsini (kimin nə iş
    /// aldığını, kimin gecikdiyini) görərdi. Bu, Python versiyasında ÜMUMİYYƏTLƏ olmayan bir
    /// görünüşdür: <c>TaskRepository</c> portunda mağaza üzrə oxu yox idi (yalnız
    /// <c>list_for_assignee</c> və <c>list_awaiting_review</c>) — yəni köçürüləcək davranış
    /// deyil, YENİ səth, ona görə qapısı açıq şəkildə qoyulmalıdır.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə <see cref="StoreScopeCategory"/> ilə ayırmaq OLMAZ</b> (SingleStore=Satıcı,
    /// ForStores=Menecer kimi): <see cref="StoreScope"/>-un öz sənədi bu iki kateqoriyanın
    /// «texniki cəhətdən eyni ola bilər» olduğunu və ayrımın AUDİT OXUNUŞU üçün qoyulduğunu
    /// deyir. Səlahiyyət qərarını ona bağlamaq məhz indicə bağladığımız növ fərziyyə olardı
    /// (<see cref="RequireStore"/> şərhi) — kateqoriya bir gün dəyişsə, sızma səssizcə açılardı.
    /// </para>
    ///
    /// <para>
    /// Bayraq daşımayan işçi üçün doğru səth <see cref="ListMyOpenTasksAsync"/>-dir —
    /// o, bayraqsızdır və işçi öz tapşırıqlarını həmişə görür.
    /// </para>
    /// </summary>
    public async Task<TaskQueryResult> ListForStoreScopeAsync(
        StoreScope actorStoreScope, Guid actorId, bool outstandingOnly = true,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        var granted = await _permissions
            .HasPermissionAsync(actorStoreScope.Tenant, actorId, StoreBoardKey, ct)
            .ConfigureAwait(false);
        if (!granted)
        {
            await _audit.WriteAsync("task.store_board.denied", actorId, actorStoreScope.Tenant, ct)
                .ConfigureAwait(false);
            return TaskQueryResult.Denied;
        }

        var tasks = await _repo.ListForStoreScopeAsync(actorStoreScope, outstandingOnly, ct).ConfigureAwait(false);
        return new TaskQueryResult(TaskWorkflowOutcome.Ok, tasks);
    }
    /// <summary>
    /// TƏSDİQ GÖZLƏYƏN sübutlar — <c>can_approve_task_evidence</c> sahibinin inbox-u.
    /// <para>
    /// <b>Niyə məhz bu bayraq:</b> təsdiqləyə bildiyini görə bilməmək mənasızdır; Python portunun
    /// öz sənədi də <c>list_awaiting_review</c>-u hərfən «<c>can_approve_task_evidence</c>
    /// sahibinin inbox-u» adlandırır. Mağaza kəsimi ƏLAVƏ qatdır, əvəzedici deyil.
    /// </para>
    /// </summary>
    public async Task<TaskQueryResult> ListAwaitingReviewAsync(
        StoreScope actorStoreScope, Guid actorId, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        var granted = await _permissions
            .HasPermissionAsync(actorStoreScope.Tenant, actorId, ApproveKey, ct)
            .ConfigureAwait(false);
        if (!granted)
        {
            await _audit.WriteAsync("task.review_queue.denied", actorId, actorStoreScope.Tenant, ct)
                .ConfigureAwait(false);
            return TaskQueryResult.Denied;
        }

        var tasks = await _repo.ListAwaitingReviewAsync(actorStoreScope, ct).ConfigureAwait(false);
        return new TaskQueryResult(TaskWorkflowOutcome.Ok, tasks);
    }

    // ─────────────────────────── PLANLAYICI: ESKALASİYA ─────────────────────────── //

    /// <summary>Vaxtı keçmiş, hələ eskalasiya olmayan tapşırıqlara BİR DƏFƏLİK bildiriş göndərir.
    /// <see cref="TaskItem.Escalate"/> öz-özünə idempotentdir.
    /// <para>
    /// Səlahiyyət yoxlaması YOXDUR və olmamalıdır: bunu istifadəçi deyil, PLANLAYICI çağırır —
    /// insan aktoru yoxdur (Python <c>escalate_overdue</c> ilə eyni).
    /// </para>
    /// </summary>
    public async Task<int> RunEscalationCycleAsync(Guid tenantId, CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted) return 0;

        var overdue = await _repo.ListOverdueUnescalatedAsync(tenantId, now, ct).ConfigureAwait(false);
        var escalated = 0;
        foreach (var task in overdue)
        {
            if (!task.NeedsEscalation(now)) continue;
            task.Escalate(now);
            await _repo.SaveAsync(task, ct).ConfigureAwait(false);
            await _events.DispatchAllAsync(task.CollectEvents(), ct).ConfigureAwait(false);
            escalated++;
        }
        return escalated;
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    /// <summary>
    /// Mağaza-kəsimli aktor üçün <paramref name="storeId"/> MƏCBURİDİR; <c>AllStores</c> üçün
    /// <c>null</c> (şəbəkə-səviyyəli tapşırıq) qanunidir.
    /// <para>
    /// <b>Niyə <see cref="StoreScopeViolationException"/> və <c>Guid.Empty</c>:</b> bu, məhz
    /// mağaza sərhədinin pozulmasıdır (mağazaya bağlı aktor sərhədsiz əməliyyat cəhd edir), ona
    /// görə telemetriyada <c>IsSecurityCritical</c> axınına düşməlidir. Cəhd edilən ID isə
    /// mövcud DEYİL — «heç bir mağaza» mənasında <c>Guid.Empty</c> yazılır və əməliyyat adının
    /// <c>.store_required</c> şəkilçisi audit-də səbəbi birmənalı edir.
    /// </para>
    /// </summary>
    private static void RequireStore(StoreScope scope, Guid? storeId, string operation)
    {
        if (scope.Category == StoreScopeCategory.AllStores)
        {
            // Şəbəkə-səviyyəli tapşırıq (storeId=null) yalnız BURADA qanunidir.
            if (storeId is Guid given) scope.Assert(given, operation);
            return;
        }

        if (storeId is not Guid sid)
            throw new StoreScopeViolationException(scope, Guid.Empty, operation + ".store_required");

        scope.Assert(sid, operation);
    }

    /// <summary>
    /// Səlahiyyət qapısı + rədd halında audit sətri.
    /// <para>
    /// <b>Yoxlama aktorun ÖZ tenant scope-u ilə aparılır</b> (<c>actorStoreScope.Tenant</c>),
    /// <c>TenantScope.Create(tenantId)</c> ilə DEYİL: Root aktoru üçün ikincisi hədəf kirayəçi
    /// üzrə süzgəc qoyardı və Root-un öz icazə sətri həmin kirayəçiyə aid olmadığı üçün
    /// yoxlama SƏHVƏN <c>false</c> qaytarardı. Cross-tenant sızma isə bir sətir yuxarıda,
    /// <c>Tenant.Assert(tenantId, …)</c> ilə bağlanır.
    /// </para>
    /// </summary>
    private async Task<bool> AllowedAsync(
        StoreScope actorStoreScope, Guid tenantId, Guid actorId,
        string permissionKey, string deniedAuditAction, CancellationToken ct)
    {
        var granted = await _permissions
            .HasPermissionAsync(actorStoreScope.Tenant, actorId, permissionKey, ct)
            .ConfigureAwait(false);
        if (granted) return true;

        await _audit.WriteAsync(deniedAuditAction, actorId, TenantScope.Create(tenantId), ct)
            .ConfigureAwait(false);
        return false;
    }

    /// <summary>
    /// Filialın MƏSUL menecerini tapır. Bir dənə olmalıdır — sıfır və ya birdən çox halında
    /// təxmini adam SEÇİLMİR.
    /// </summary>
    private async Task<(Guid? ManagerId, TaskWorkflowOutcome Outcome)> ResolveStoreManagerAsync(
        StoreScope actorStoreScope, Guid storeId, CancellationToken ct)
    {
        var staff = await _directory
            .ListActiveByStoreAsync(actorStoreScope.Tenant, storeId, ct)
            .ConfigureAwait(false);

        Guid? found = null;
        foreach (var person in staff ?? Array.Empty<EmployeeSummary>())
        {
            if (person.Role != SystemRole.StoreManager) continue;
            if (found is not null) return (null, TaskWorkflowOutcome.StoreManagerAmbiguous);
            found = person.Id;
        }

        return found is Guid id
            ? (id, TaskWorkflowOutcome.Ok)
            : (null, TaskWorkflowOutcome.StoreManagerMissing);
    }

    /// <summary>
    /// Nəticənin istifadəçi mətni — TƏK mənbə. Ekran öz sətirlərini yazsaydı, eyni nəticə
    /// iki ekranda iki cür izah olunardı.
    /// </summary>
    public static string DescribeOutcome(TaskWorkflowOutcome outcome) => outcome switch
    {
        TaskWorkflowOutcome.Ok => "Əməliyyat tamamlandı.",
        TaskWorkflowOutcome.UntrustedClock =>
            "Server saatı təsdiqlənmədi — tapşırıq vaxtı etibarsız olardı. Bağlantını yoxlayıb yenidən cəhd edin.",
        TaskWorkflowOutcome.NotFound => "Tapşırıq tapılmadı.",
        TaskWorkflowOutcome.InvalidInput =>
            "Başlıq 3–200 simvol olmalı, son tarix isə indidən sonra seçilməlidir.",
        TaskWorkflowOutcome.InvalidState =>
            "Tapşırığın cari vəziyyəti bu əməliyyata imkan vermir (icraçı öz sübutunu özü təsdiqləyə bilməz).",
        TaskWorkflowOutcome.Unauthorized => "Bu tapşırıq sizə təyin olunmayıb.",
        TaskWorkflowOutcome.PermissionDenied => "Bu əməliyyat üçün səlahiyyətiniz yoxdur.",
        TaskWorkflowOutcome.StoreManagerMissing =>
            "Filiala menecer təyin edilməyib — əvvəlcə Filiallar ekranından filialın menecerini təyin edin, sonra tapşırığı yenidən yaradın.",
        TaskWorkflowOutcome.StoreManagerAmbiguous =>
            "Filialda birdən çox menecer var — tapşırığın kimə aid olduğu birmənalı deyil. Konkret şəxs seçib tapşırığı adına yaradın.",
        _ => "Əməliyyat icra edilə bilmədi.",
    };
}

public enum TaskWorkflowOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidInput = 3,
    InvalidState = 4,

    /// <summary>Sahiblik pozuntusu — tapşırıq aktora təyin olunmayıb.</summary>
    Unauthorized = 5,

    /// <summary>Səlahiyyət bayrağı yoxdur (<c>can_assign_tasks</c> / <c>can_approve_task_evidence</c>).</summary>
    PermissionDenied = 6,

    /// <summary>Filiala menecer təyin edilməyib — təxmini adam SEÇİLMİR.</summary>
    StoreManagerMissing = 7,

    /// <summary>Filialda birdən çox menecer var — hansının məsul olduğunu insan seçməlidir.</summary>
    StoreManagerAmbiguous = 8,
}

public sealed record TaskWorkflowResult(TaskWorkflowOutcome Outcome, TaskEntity? Task);

/// <summary>Oxu əməliyyatının nəticəsi — icazə rədd edilibsə siyahı BOŞ, outcome isə səbəbi daşıyır.</summary>
public sealed record TaskQueryResult(TaskWorkflowOutcome Outcome, IReadOnlyList<TaskEntity> Tasks)
{
    public static TaskQueryResult Denied { get; } =
        new(TaskWorkflowOutcome.PermissionDenied, Array.Empty<TaskEntity>());
}
