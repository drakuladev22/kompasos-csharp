using System;
using System.Collections.Generic;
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
/// SPEC bölmə 6 — Tapşırıq axını (Python <c>task_workflow.py</c> kompakt köçürməsi).
/// <para>
/// <b>İki ayrı səlahiyyət (can_assign_tasks vs can_approve_task_evidence):</b> tapşırığı verən
/// öz sübutunu təsdiqləyə bilməz. Aqreqat <see cref="TaskItem.Approve"/>/<see cref="TaskItem.Reject"/>
/// self-review yoxlamasını daşıyır.
/// </para>
/// <para>
/// <b>Self-correction (v2 Faza 4.2):</b> <see cref="TaskSource.EmployeeSelfCorrection"/>-də
/// assignee=assignedBy — həmin qadağa hər iki halda işə düşür.
/// </para>
/// </summary>
public sealed class TaskWorkflowUseCase
{
    private readonly ITaskRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public TaskWorkflowUseCase(
        ITaskRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    // ─────────────────────────── ASSIGN ─────────────────────────── //

    /// <summary>
    /// Yeni tapşırıq təyin edir.
    /// <para>
    /// <b>Batch D — Wave 13 D8 StoreScope integration:</b> tapşırığın optional <c>storeId</c>-si
    /// verilibsə, aktorun scope-u həmin mağazanı əhatə etməlidir. Store Manager öz mağazasından
    /// kənar mağazaya tapşırıq təyin edə bilməz — cross-store manageri leakage-in qarşısı.
    /// <c>storeId=null</c> (şəbəkə-səviyyəli tapşırıq — məs. Root direktivi) üçün scope check
    /// atlanır: təsisatı təyin edən HR/Root scope-u onsuz da AllStores olur.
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
        if (storeId is Guid sid)
            actorStoreScope.Assert(sid, "task.assign");
        return await AssignInternalAsync(tenantId, title, assigneeId, assignedBy, deadline,
            description, priority, storeId, requiresEvidence, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D8: StoreScope overload istifadə et — cross-store task assign qadağandır.")]
    public Task<TaskWorkflowResult> AssignAsync(
        Guid tenantId, string title, Guid assigneeId, Guid assignedBy,
        DateTimeOffset deadline,
        string description = "", TaskPriority priority = TaskPriority.Normal,
        Guid? storeId = null, bool requiresEvidence = true,
        CancellationToken ct = default) =>
        AssignInternalAsync(tenantId, title, assigneeId, assignedBy, deadline,
            description, priority, storeId, requiresEvidence, ct);

    private async Task<TaskWorkflowResult> AssignInternalAsync(
        Guid tenantId, string title, Guid assigneeId, Guid assignedBy,
        DateTimeOffset deadline,
        string description, TaskPriority priority,
        Guid? storeId, bool requiresEvidence,
        CancellationToken ct)
    {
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
                source: TaskSource.Assigned);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("task.assign.invalid", assignedBy, TenantScope.Root, ct).ConfigureAwait(false);
            return new TaskWorkflowResult(TaskWorkflowOutcome.InvalidInput, null);
        }

        await _repo.SaveAsync(task, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(task.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("task.assign.created", assignedBy, TenantScope.Root, ct).ConfigureAwait(false);
        return new TaskWorkflowResult(TaskWorkflowOutcome.Ok, task);
    }

    /// <summary>v2 Faza 4.2 — işçi ÖZÜ üçün self-correction tapşırığı yaradır.</summary>
    public async Task<TaskWorkflowResult> RequestSelfCorrectionAsync(
        Guid tenantId, string title, Guid employeeId, DateTimeOffset deadline,
        string description = "",
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TaskWorkflowResult(TaskWorkflowOutcome.UntrustedClock, null);

        TaskEntity task;
        try
        {
            task = new TaskEntity(
                taskId: Guid.NewGuid(), tenantId: tenantId, title: title,
                assigneeId: employeeId, assignedBy: employeeId,
                deadline: deadline, createdAt: now,
                description: description, requiresEvidence: true,
                source: TaskSource.EmployeeSelfCorrection);
        }
        catch (InvalidOperationException)
        {
            return new TaskWorkflowResult(TaskWorkflowOutcome.InvalidInput, null);
        }

        await _repo.SaveAsync(task, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(task.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("task.self_correction.created", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return new TaskWorkflowResult(TaskWorkflowOutcome.Ok, task);
    }

    // ─────────────────────────── SUBMIT EVIDENCE ─────────────────────────── //

    /// <summary>
    /// Sübut faylı təhkim edir. Wave 13 D8: task-ın <c>storeId</c>-si varsa scope yoxlanılır.
    /// </summary>
    public async Task<TaskWorkflowResult> SubmitEvidenceAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid taskId, Guid assigneeId,
        IEnumerable<string> evidenceUrls,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        // Scope check task-ın storeId-si ilə: task əvvəlcədən yüklənilir; ikinci load LegacyAsync-da
        // baş verir (kiçik overhead — testlərin oxunuşuna dəyməyəcək qədər).
        var task = await _repo.GetByIdAsync(tenantId, taskId, ct).ConfigureAwait(false);
        if (task is null) return new TaskWorkflowResult(TaskWorkflowOutcome.NotFound, null);
        if (task.StoreId is Guid sid)
            actorStoreScope.Assert(sid, "task.submit_evidence");
        return await SubmitEvidenceLegacyAsync(tenantId, taskId, assigneeId, evidenceUrls, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D8: StoreScope overload istifadə et — task cross-store leakage qadağandır.")]
    public Task<TaskWorkflowResult> SubmitEvidenceAsync(
        Guid tenantId, Guid taskId, Guid assigneeId,
        IEnumerable<string> evidenceUrls,
        CancellationToken ct = default) =>
        SubmitEvidenceLegacyAsync(tenantId, taskId, assigneeId, evidenceUrls, ct);

    private async Task<TaskWorkflowResult> SubmitEvidenceLegacyAsync(
        Guid tenantId, Guid taskId, Guid assigneeId,
        IEnumerable<string> evidenceUrls,
        CancellationToken ct)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TaskWorkflowResult(TaskWorkflowOutcome.UntrustedClock, null);

        var task = await _repo.GetByIdAsync(tenantId, taskId, ct).ConfigureAwait(false);
        if (task is null) return new TaskWorkflowResult(TaskWorkflowOutcome.NotFound, null);
        if (task.AssigneeId != assigneeId)
        {
            await _audit.WriteAsync("task.submit.wrong_assignee", assigneeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new TaskWorkflowResult(TaskWorkflowOutcome.Unauthorized, task);
        }

        try { task.SubmitEvidence(evidenceUrls, now); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("task.submit.invalid_state", assigneeId, TenantScope.Root, ct).ConfigureAwait(false);
            return new TaskWorkflowResult(TaskWorkflowOutcome.InvalidState, task);
        }

        await _repo.SaveAsync(task, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(task.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("task.submit.recorded", assigneeId, TenantScope.Root, ct).ConfigureAwait(false);
        return new TaskWorkflowResult(TaskWorkflowOutcome.Ok, task);
    }

    // ─────────────────────────── APPROVE / REJECT ─────────────────────────── //

    /// <summary>Sübutu təsdiqləyir. Wave 13 D8: task-ın <c>storeId</c>-si varsa scope yoxlanılır.</summary>
    public async Task<TaskWorkflowResult> ApproveEvidenceAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid taskId, Guid reviewerId,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, taskId, ct).ConfigureAwait(false);
        if (loaded is null) return new TaskWorkflowResult(TaskWorkflowOutcome.NotFound, null);
        if (loaded.StoreId is Guid sid)
            actorStoreScope.Assert(sid, "task.approve_evidence");
        return await ApproveEvidenceLegacyAsync(tenantId, taskId, reviewerId, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D8: StoreScope overload istifadə et — task cross-store leakage qadağandır.")]
    public Task<TaskWorkflowResult> ApproveEvidenceAsync(
        Guid tenantId, Guid taskId, Guid reviewerId,
        CancellationToken ct = default) =>
        ApproveEvidenceLegacyAsync(tenantId, taskId, reviewerId, ct);

    private async Task<TaskWorkflowResult> ApproveEvidenceLegacyAsync(
        Guid tenantId, Guid taskId, Guid reviewerId,
        CancellationToken ct)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TaskWorkflowResult(TaskWorkflowOutcome.UntrustedClock, null);

        var task = await _repo.GetByIdAsync(tenantId, taskId, ct).ConfigureAwait(false);
        if (task is null) return new TaskWorkflowResult(TaskWorkflowOutcome.NotFound, null);

        try { task.Approve(reviewerId, now); }
        catch (InvalidOperationException)
        {
            // Self-review qadağası VƏ ya EvidenceSubmitted deyilsə.
            await _audit.WriteAsync("task.approve.invalid_or_self", reviewerId, TenantScope.Root, ct).ConfigureAwait(false);
            return new TaskWorkflowResult(TaskWorkflowOutcome.InvalidState, task);
        }

        await _repo.SaveAsync(task, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(task.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("task.approve.granted", reviewerId, TenantScope.Root, ct).ConfigureAwait(false);
        return new TaskWorkflowResult(TaskWorkflowOutcome.Ok, task);
    }

    /// <summary>Sübutu rədd edir. Wave 13 D8: task-ın <c>storeId</c>-si varsa scope yoxlanılır.</summary>
    public async Task<TaskWorkflowResult> RejectEvidenceAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid taskId, Guid reviewerId, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, taskId, ct).ConfigureAwait(false);
        if (loaded is null) return new TaskWorkflowResult(TaskWorkflowOutcome.NotFound, null);
        if (loaded.StoreId is Guid sid)
            actorStoreScope.Assert(sid, "task.reject_evidence");
        return await RejectEvidenceLegacyAsync(tenantId, taskId, reviewerId, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D8: StoreScope overload istifadə et — task cross-store leakage qadağandır.")]
    public Task<TaskWorkflowResult> RejectEvidenceAsync(
        Guid tenantId, Guid taskId, Guid reviewerId, string reason,
        CancellationToken ct = default) =>
        RejectEvidenceLegacyAsync(tenantId, taskId, reviewerId, reason, ct);

    private async Task<TaskWorkflowResult> RejectEvidenceLegacyAsync(
        Guid tenantId, Guid taskId, Guid reviewerId, string reason,
        CancellationToken ct)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TaskWorkflowResult(TaskWorkflowOutcome.UntrustedClock, null);

        var task = await _repo.GetByIdAsync(tenantId, taskId, ct).ConfigureAwait(false);
        if (task is null) return new TaskWorkflowResult(TaskWorkflowOutcome.NotFound, null);

        try { task.Reject(reviewerId, now, reason); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("task.reject.invalid_or_self", reviewerId, TenantScope.Root, ct).ConfigureAwait(false);
            return new TaskWorkflowResult(TaskWorkflowOutcome.InvalidState, task);
        }

        await _repo.SaveAsync(task, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(task.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("task.reject.recorded", reviewerId, TenantScope.Root, ct).ConfigureAwait(false);
        return new TaskWorkflowResult(TaskWorkflowOutcome.Ok, task);
    }

    // ─────────────────────────── PLANLAYICI: ESKALASİYA ─────────────────────────── //

    /// <summary>Vaxtı keçmiş, hələ eskalasiya olmayan tapşırıqlara BİR DƏFƏLİK bildiriş göndərir.
    /// <see cref="TaskItem.Escalate"/> öz-özünə idempotentdir.</summary>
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
}

public enum TaskWorkflowOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidInput = 3,
    InvalidState = 4,
    Unauthorized = 5,
}

public sealed record TaskWorkflowResult(TaskWorkflowOutcome Outcome, TaskEntity? Task);
