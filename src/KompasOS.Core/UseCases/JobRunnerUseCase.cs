using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Jobs;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>SPEC Faza 11 — Planlayıcı QURAŞDIRMA səhvi (işə salınma anında çökməli).</summary>
public class SchedulerException : Exception
{
    public SchedulerException(string message) : base(message) { }
}

public sealed class DuplicateJobException : SchedulerException
{
    public DuplicateJobException(string jobKey) : base($"'{jobKey}' açarı üçün iş artıq qeydiyyatdadır.") { }
}

/// <summary>
/// SPEC Faza 11 — Vaxtı çatmış işləri icarə altında icra edən dövrə.
/// Python <c>job_runner.py::JobRunner</c> köçürməsi.
/// <para>
/// <b>REYESTR VS `if job == ...`:</b> zəncir dəyişikliyi bütün gecə işlərini risk altına salır;
/// reyestrdə hər iş AYRI vahiddir və birinin çökməsi digərlərini dayandırmır (bax modul başlığı).
/// </para>
/// <para>
/// <b>İCARƏ TƏTBİQ QATINDA YOX, DB-DƏDİR:</b> `Acquire` atomik `INSERT ... ON CONFLICT DO NOTHING`
/// icra edir. Tətbiq-səviyyəli kilid çox-terminallı quraşdırmada heç nə qorumur.
/// </para>
/// <para>
/// <b>ÇÖKMÜŞ İNSTANSİYA:</b> heartbeat YOXDUR — icarənin son istifadə tarixi var
/// (<c>leased_until</c>), vaxtı keçmiş icarəni istənilən instansiya geri götürə bilər.
/// </para>
/// <para>
/// <b>ZƏMANƏT AT-LEAST-ONCE:</b> qeydiyyatdan keçən hər iş İDEMPOTENT olmalıdır (müqavilə).
/// </para>
/// <para>
/// <b>GECİKMİŞ İCRA (CATCH-UP):</b> masaüstü tətbiqdir — kompüter gecə söndürülmüş ola bilər.
/// Slot həmişə SON KEÇMİŞ sərhəddir. Bir neçə gün geri qayıdılmır (yalnız son slot).
/// </para>
/// <para>
/// <b>AĞIR/YÜNGÜL AYRIMI:</b> GUI axını dondurmasın deyə — <see cref="RunDueAsync"/>-in
/// <c>includeHeavy</c> defoltu YOXDUR.
/// </para>
/// </summary>
public sealed class JobRunnerUseCase
{
    private readonly IScheduledJobRepository _runs;
    private readonly IJobRunnerLimits _limits;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;
    private readonly string _instanceId;
    private readonly Dictionary<string, ScheduledJob> _registry = new(StringComparer.Ordinal);

    public JobRunnerUseCase(
        IScheduledJobRepository runs, IJobRunnerLimits limits,
        IServerClock clock, IAuditLog audit, string instanceId)
    {
        _runs = runs;
        _limits = limits;
        _clock = clock;
        _audit = audit;
        var cleaned = (instanceId ?? string.Empty).Trim();
        if (cleaned.Length == 0)
            throw new SchedulerException("Planlayıcı instansiya identifikatoru boş ola bilməz.");
        _instanceId = cleaned;
    }

    /// <summary>
    /// İşi reyestrə yazır. İKİQAT QEYDİYYAT SÜKUTLA UDULMUR — quraşdırma qüsurudur.
    /// </summary>
    public void Register(ScheduledJob job)
    {
        if (_registry.ContainsKey(job.Key))
            throw new DuplicateJobException(job.Key);
        _registry[job.Key] = job;
    }

    public IReadOnlyCollection<string> RegisteredJobKeys => _registry.Keys.ToList().AsReadOnly();
    public string InstanceId => _instanceId;

    public async Task<SchedulerRunReport> RunDueAsync(
        Guid tenantId, bool includeHeavy, CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var settings = await _limits.LoadAsync(tenantId, ct).ConfigureAwait(false);
        var nightlyHour = Math.Min(23, Math.Max(0, settings.NightlyHour));
        var leaseMinutes = Math.Max(1, settings.LeaseMinutes);
        var maxAttempts = Math.Max(1, settings.MaxAttempts);

        var outcomes = new List<JobOutcome>();
        foreach (var job in _registry.Values)
        {
            var slot = SlotFor(job.Cadence, now, nightlyHour);
            outcomes.Add(await RunOneAsync(job, tenantId, now, slot, includeHeavy, leaseMinutes, maxAttempts, ct)
                .ConfigureAwait(false));
        }
        var report = new SchedulerRunReport(tenantId, now, includeHeavy, outcomes);
        // AQREQAT audit sətri — icra baş veribsə (attrition_risk.py naxışı).
        if (report.Executed > 0)
        {
            await _audit.WriteAsync(
                $"scheduled_jobs.executed:{report.Executed}:{report.Succeeded}:" +
                $"{report.FailedJobs.Count}:{_instanceId}", subjectId: null, auditScope, ct).ConfigureAwait(false);
        }
        return report;
    }

    private async Task<JobOutcome> RunOneAsync(
        ScheduledJob job, Guid tenantId, DateTimeOffset now, DateTimeOffset scheduledFor,
        bool includeHeavy, int leaseMinutes, int maxAttempts, CancellationToken ct)
    {
        if (!job.Enabled)
            return new JobOutcome(job.Key, scheduledFor, JobOutcomeState.Disabled, "İş söndürülüb");
        if (job.IsHeavy && !includeHeavy)
            return new JobOutcome(job.Key, scheduledFor, JobOutcomeState.SkippedHeavy,
                "Ağır iş yalnız-yüngül rejimində atlanır");

        var acquired = await _runs.AcquireAsync(
            tenantId, job.Key, scheduledFor, _instanceId, now,
            leasedUntil: now.AddMinutes(leaseMinutes), maxAttempts, ct).ConfigureAwait(false);
        if (!acquired)
            return new JobOutcome(job.Key, scheduledFor, JobOutcomeState.NotAcquired,
                "İcarə alınmadı (başqa instansiya, tamamlanmış slot və ya cəhd tavanı)");

        try
        {
            var detail = await job.Handler(
                new JobExecutionContext(tenantId, job.Key, scheduledFor, now), ct).ConfigureAwait(false);
            var (finishedAt, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
            await _runs.MarkSucceededAsync(tenantId, job.Key, scheduledFor, _instanceId, finishedAt, detail, ct)
                .ConfigureAwait(false);
            return new JobOutcome(job.Key, scheduledFor, JobOutcomeState.Succeeded, detail);
        }
        // Geniş `catch` QƏSDƏNDİR: işin hansı istisnanı atacağını planlayıcı bilə bilməz və
        // məhz onu təcrid etmək bu blokun məqsədidir. Başqa işlərin dövrəsi davam etməlidir.
        catch (Exception ex)
        {
            var message = TrimError($"{ex.GetType().Name}: {ex.Message}");
            var (finishedAt, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
            await _runs.MarkFailedAsync(tenantId, job.Key, scheduledFor, _instanceId, finishedAt, message, ct)
                .ConfigureAwait(false);
            return new JobOutcome(job.Key, scheduledFor, JobOutcomeState.Failed,
                ErrorAz: $"İş icra edilə bilmədi: {message}");
        }
    }

    /// <summary>
    /// Bu anın aid olduğu SON KEÇMİŞ slot (gecikmiş icranın açarı). Yerli zonanı burada bilmirik
    /// — <see cref="IServerClock"/> UTC-də verir; test və istehsalatın hər ikisi eyni davranış
    /// üçün UTC-dəki slotu istifadə edir (Azərbaycan DST-siz).
    /// </summary>
    internal static DateTimeOffset SlotFor(JobCadence cadence, DateTimeOffset now, int nightlyHour)
    {
        if (cadence == JobCadence.Hourly)
            return new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, now.Offset);
        var slot = new DateTimeOffset(now.Year, now.Month, now.Day, nightlyHour, 0, 0, now.Offset);
        // Sərhəd: TAM `nightlyHour:00:00`-da slot BUGÜNKÜDÜR (`<` müqayisəsi) — iş sərhəd anında
        // dərhal icra oluna bilər.
        if (now < slot) slot = slot.AddDays(-1);
        return slot;
    }

    private static string TrimError(string text)
        => text.Length <= 512 ? text : text[..512];
}

/// <summary>Bir işin icra hesabatı.</summary>
public sealed class SchedulerRunReport
{
    public SchedulerRunReport(Guid tenantId, DateTimeOffset startedAt, bool includeHeavy, IReadOnlyList<JobOutcome> outcomes)
    {
        TenantId = tenantId;
        StartedAt = startedAt;
        IncludeHeavy = includeHeavy;
        Outcomes = outcomes;
    }

    public Guid TenantId { get; }
    public DateTimeOffset StartedAt { get; }
    public bool IncludeHeavy { get; }
    public IReadOnlyList<JobOutcome> Outcomes { get; }

    public int Executed => Outcomes.Count(o => o.WasExecuted);
    public int Succeeded => Outcomes.Count(o => o.State == JobOutcomeState.Succeeded);
    public IReadOnlyList<string> FailedJobs => Outcomes.Where(o => o.State == JobOutcomeState.Failed)
        .Select(o => o.JobKey).ToList();
    public IReadOnlyList<string> SkippedHeavy => Outcomes.Where(o => o.State == JobOutcomeState.SkippedHeavy)
        .Select(o => o.JobKey).ToList();
}

/// <summary>
/// Planlayıcı sətrinin repository-si. Atomik `AcquireAsync` = `INSERT ... ON CONFLICT DO NOTHING`
/// (SPEC — icarənin bütün müdafiəsi bu bir metodda).
/// </summary>
public interface IScheduledJobRepository
{
    Task<bool> AcquireAsync(
        Guid tenantId, string jobKey, DateTimeOffset scheduledFor, string instanceId,
        DateTimeOffset now, DateTimeOffset leasedUntil, int maxAttempts, CancellationToken ct = default);

    Task<bool> MarkSucceededAsync(
        Guid tenantId, string jobKey, DateTimeOffset scheduledFor, string instanceId,
        DateTimeOffset finishedAt, string? resultDetail, CancellationToken ct = default);

    Task<bool> MarkFailedAsync(
        Guid tenantId, string jobKey, DateTimeOffset scheduledFor, string instanceId,
        DateTimeOffset finishedAt, string error, CancellationToken ct = default);
}

public sealed record JobRunnerSettings(
    int NightlyHour,
    int LeaseMinutes,
    int MaxAttempts,
    int PollIntervalMinutes);

public interface IJobRunnerLimits
{
    Task<JobRunnerSettings> LoadAsync(Guid tenantId, CancellationToken ct = default);
}
