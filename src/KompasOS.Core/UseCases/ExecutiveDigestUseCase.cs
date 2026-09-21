using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Digests;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC kompas1.md Faza 6 — İcra Xülasəsi konfiqurasiya + planlayıcı girişi
/// (Python <c>executive_digest.py</c> köçürməsi).
/// <para>
/// <b>İKİ MEXANİZM BİR-BİRİNİ TAMAMLAYIR:</b>
/// (1) `app_scheduled_job_runs` — planlayıcının BU GÜNKÜ yoxlama dövrəsinin bir dəfə işləməsi
///     (kobud, çox-terminallı mühafizə — burada yoxdur, planlayıcının vəzifəsidir);
/// (2) <see cref="ExecutiveDigestConfig.LastSentAt"/> — BU SƏTİR üçün son göndəriş nə vaxt idi
///     (incə, sətir-səviyyəli, təkrar-göndərmənin həqiqi qapısı).
/// </para>
/// <para>
/// <b>BOŞ DÖVR SÜKUTLA ATLANMIR:</b> xülasə HƏMİŞƏ göndərilir (hətta bütün göstəricilər 0 olsa da).
/// Sükutla atlansaydı, «bu həftə heç nə olmayıb» ilə «planlayıcı sınıb» arasındakı fərq
/// görünməzdi (bax Python modul başlığı).
/// </para>
/// </summary>
public sealed class ExecutiveDigestUseCase
{
    private const int WeeklyDedupeGapDays = 6;

    private readonly IExecutiveDigestRepository _repo;
    private readonly IDigestMetricProvider _provider;
    private readonly IDigestNotifier _notifier;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public ExecutiveDigestUseCase(
        IExecutiveDigestRepository repo, IDigestMetricProvider provider,
        IDigestNotifier notifier, IPermissionService permissions,
        IServerClock clock, IAuditLog audit)
    {
        _repo = repo; _provider = provider; _notifier = notifier;
        _permissions = permissions; _clock = clock; _audit = audit;
    }

    // ─────────────────────────── ROOT YAZI YOLU ─────────────────────────── //

    /// <summary>
    /// Cari tenant üçün konfiqurasiya olunmuş digest siyahısı.
    /// <para>
    /// <b>Batch D — Wave 13 D9 StoreScope integration (AllStores tələbi):</b> Executive Digest
    /// tenant-in İCRA rəhbərliyi üçün toplu göstərici yığımıdır — HR/CEO/Root scope-u AllStores;
    /// Store Manager öz mağazasına göndərilən digest-ə abunə ola bilməz (digest kitabçası
    /// «şəbəkə göstəriciləri» başlığındadır və <c>can_configure_executive_digest</c> flag-i
    /// Store Manager-a defolt verilmir; scope struktur ikinci qatdır).
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<ExecutiveDigestConfig>> ListForManagementAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.AssertAllStores("digest.list");
        return await ListForManagementInternalAsync(tenantId, actorId, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — digest AllStores mütləq tələbdir.")]
    public Task<IReadOnlyList<ExecutiveDigestConfig>> ListForManagementAsync(
        Guid tenantId, Guid actorId, CancellationToken ct = default) =>
        ListForManagementInternalAsync(tenantId, actorId, ct);

    private async Task<IReadOnlyList<ExecutiveDigestConfig>> ListForManagementInternalAsync(
        Guid tenantId, Guid actorId, CancellationToken ct)
    {
        await RequireAsync(TenantScope.Create(tenantId), actorId, "digest.list", ct).ConfigureAwait(false);
        return await _repo.ListForTenantAsync(TenantScope.Create(tenantId), includeInactive: true, ct).ConfigureAwait(false);
    }

    public async Task<ExecutiveDigestConfig> ConfigureAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId,
        string recipientRole, DigestFrequency frequency, IReadOnlyList<DigestMetric> metrics,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.AssertAllStores("digest.configure");
        return await ConfigureInternalAsync(tenantId, actorId, recipientRole, frequency, metrics, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — digest AllStores mütləq tələbdir.")]
    public Task<ExecutiveDigestConfig> ConfigureAsync(
        Guid tenantId, Guid actorId,
        string recipientRole, DigestFrequency frequency, IReadOnlyList<DigestMetric> metrics,
        CancellationToken ct = default) =>
        ConfigureInternalAsync(tenantId, actorId, recipientRole, frequency, metrics, ct);

    private async Task<ExecutiveDigestConfig> ConfigureInternalAsync(
        Guid tenantId, Guid actorId,
        string recipientRole, DigestFrequency frequency, IReadOnlyList<DigestMetric> metrics,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        await RequireAsync(TenantScope.Create(tenantId), actorId, "digest.configure", ct).ConfigureAwait(false);

        var entry = new ExecutiveDigestConfig(
            id: null, tenantId: tenantId, recipientRole: recipientRole,
            frequency: frequency, metrics: metrics, createdBy: actorId);
        var saved = await _repo.SaveAsync(TenantScope.Create(tenantId), entry, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"digest.configured:{saved.Id}:{frequency}", actorId, auditScope, ct).ConfigureAwait(false);
        return saved;
    }

    public async Task DeactivateAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, Guid configId, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.AssertAllStores("digest.deactivate");
        await DeactivateInternalAsync(tenantId, actorId, configId, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — digest AllStores mütləq tələbdir.")]
    public Task DeactivateAsync(Guid tenantId, Guid actorId, Guid configId, CancellationToken ct = default) =>
        DeactivateInternalAsync(tenantId, actorId, configId, ct);

    private async Task DeactivateInternalAsync(Guid tenantId, Guid actorId, Guid configId, CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        await RequireAsync(TenantScope.Create(tenantId), actorId, "digest.deactivate", ct).ConfigureAwait(false);
        await _repo.DeactivateAsync(TenantScope.Create(tenantId), configId, actorId, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"digest.deactivated:{configId}", actorId, auditScope, ct).ConfigureAwait(false);
    }

    // ─────────────────────────── PLANLAYICI ─────────────────────────── //

    /// <summary>Gecəlik giriş — hər aktiv sətir üçün DUE-olmasını yoxlayır və göndərir.
    /// <b>Aktor yoxdur:</b> bunu planlayıcı çağırır, düymə yox — səlahiyyət yoxlanmır.</summary>
    public async Task<DigestRunReport> RunAsync(
        Guid tenantId, DateTimeOffset now, DateTimeOffset scheduledFor,
        int weeklyWeekdayIso = 1,
        CancellationToken ct = default)
    {
        if (weeklyWeekdayIso < 1 || weeklyWeekdayIso > 7)
            weeklyWeekdayIso = Math.Min(7, Math.Max(1, weeklyWeekdayIso));

        var today = DateOnly.FromDateTime(scheduledFor.UtcDateTime);
        var scope = TenantScope.Create(tenantId);
        var configs = await _repo.ListForTenantAsync(scope, includeInactive: false, ct).ConfigureAwait(false);

        var sent = 0;
        foreach (var config in configs)
        {
            var window = DueWindow(config, today, weeklyWeekdayIso);
            if (window is null) continue;
            var (periodStart, periodEnd) = window.Value;

            var lines = await ComputeMetricLinesAsync(scope, config.Metrics, periodStart, periodEnd, ct).ConfigureAwait(false);
            await _notifier.DeliverAsync(tenantId, config, periodStart, periodEnd, lines, ct).ConfigureAwait(false);
            if (config.Id is Guid cid)
                await _repo.MarkSentAsync(scope, cid, now, ct).ConfigureAwait(false);
            config.MarkSent(now);
            sent++;
        }

        return new DigestRunReport(Evaluated: configs.Count, Sent: sent);
    }

    private async Task<IReadOnlyList<string>> ComputeMetricLinesAsync(
        TenantScope scope, IReadOnlyList<DigestMetric> metrics,
        DateOnly start, DateOnly end, CancellationToken ct)
    {
        var lines = new List<string>();
        foreach (var m in metrics)
        {
            var value = await _provider.MetricValueAsync(scope, m, start, end, ct).ConfigureAwait(false);
            lines.Add($"{LabelOf(m)}: {value}");
        }
        return lines;
    }

    private static string LabelOf(DigestMetric m) => m switch
    {
        DigestMetric.FineCount => "Cərimə sayı",
        DigestMetric.OvertimeHours => "Overtime saatı",
        DigestMetric.TurnoverRisk => "Turnover riski",
        DigestMetric.OpenExceptionCount => "Açıq istisnalar",
        DigestMetric.LateCheckInCount => "Gecikən check-in",
        _ => m.ToString(),
    };

    /// <summary>
    /// Göndəriləcək dövr. Aralıq YARI-AÇIQDIR: <c>[Start, End)</c>.
    ///
    /// <para>
    /// <b>Niyə vurğulanır:</b> SQL tərəfi əvvəl <c>BETWEEN</c> işlədirdi və bitişi DƏ
    /// daxil edirdi. Nəticədə gündəlik digest dünəni VƏ bugünkü natamam günü sayırdı;
    /// sabahkı digest isə həmin günü BİR DAHA sayırdı. Rəqəmlər ağlabatan göründüyü
    /// üçün qüsur uzun müddət görünməz qalırdı (düzəldildi 2026-09-21).
    /// </para>
    /// </summary>
    internal static (DateOnly Start, DateOnly End)? DueWindow(
        ExecutiveDigestConfig config, DateOnly today, int weeklyWeekdayIso)
    {
        if (config.Frequency == DigestFrequency.Daily)
        {
            if (config.LastSentAt is DateTimeOffset ls && LocalDate(ls) >= today) return null;
            return (today.AddDays(-1), today);
        }
        if (config.Frequency == DigestFrequency.Weekly)
        {
            // ISO həftə günü: Bazar ertəsi=1, ..., Bazar=7.
            var iso = today.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)today.DayOfWeek;
            if (iso != weeklyWeekdayIso) return null;
            if (config.LastSentAt is DateTimeOffset ls2)
            {
                var gap = today.DayNumber - LocalDate(ls2).DayNumber;
                if (gap < WeeklyDedupeGapDays) return null;
            }
            return (today.AddDays(-7), today);
        }
        // MONTHLY hələ dəstəklənmir — bax Python modul başlığı.
        return null;
    }

    private static DateOnly LocalDate(DateTimeOffset moment) => DateOnly.FromDateTime(moment.UtcDateTime);

    private async Task RequireAsync(TenantScope scope, Guid actorId, string auditKey, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(scope, actorId, Permission.CanConfigureExecutiveDigest, ct).ConfigureAwait(false))
            return;
        await _audit.WriteAsync($"{auditKey}.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException("«can_configure_executive_digest» səlahiyyəti yoxdur.");
    }
}

public sealed record DigestRunReport(int Evaluated, int Sent)
{
    public int NotDue => Evaluated - Sent;
}

/// <summary>Executive digest konfiqurasiyası repository portu.
/// <remarks>Wave 10 B: köhnə imzalar [Obsolete] — TenantScope-a keç.</remarks></summary>
public interface IExecutiveDigestRepository
{
    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<ExecutiveDigestConfig>> ListForTenantAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default);
    Task<IReadOnlyList<ExecutiveDigestConfig>> ListForTenantAsync(TenantScope tenantScope, bool includeInactive, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListForTenantAsync(tenantScope?.TenantId ?? Guid.Empty, includeInactive, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<ExecutiveDigestConfig> SaveAsync(ExecutiveDigestConfig entry, CancellationToken ct = default);
    Task<ExecutiveDigestConfig> SaveAsync(TenantScope tenantScope, ExecutiveDigestConfig entry, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveAsync(entry, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task DeactivateAsync(Guid tenantId, Guid configId, Guid changedBy, CancellationToken ct = default);
    Task DeactivateAsync(TenantScope tenantScope, Guid configId, Guid changedBy, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return DeactivateAsync(tenantScope?.TenantId ?? Guid.Empty, configId, changedBy, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task MarkSentAsync(Guid tenantId, Guid configId, DateTimeOffset sentAt, CancellationToken ct = default);
    Task MarkSentAsync(TenantScope tenantScope, Guid configId, DateTimeOffset sentAt, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return MarkSentAsync(tenantScope?.TenantId ?? Guid.Empty, configId, sentAt, ct);
#pragma warning restore CS0618
    }
}

/// <summary>Digest metrik provayderi.
/// <remarks>Wave 10 B: köhnə imza [Obsolete] — TenantScope-a keç.</remarks></summary>
public interface IDigestMetricProvider
{
    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<string> MetricValueAsync(Guid tenantId, DigestMetric metric, DateOnly start, DateOnly end, CancellationToken ct = default);
    Task<string> MetricValueAsync(TenantScope tenantScope, DigestMetric metric, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return MetricValueAsync(tenantScope?.TenantId ?? Guid.Empty, metric, start, end, ct);
#pragma warning restore CS0618
    }
}

public interface IDigestNotifier
{
    Task DeliverAsync(Guid tenantId, ExecutiveDigestConfig config,
        DateOnly periodStart, DateOnly periodEnd, IReadOnlyList<string> lines, CancellationToken ct = default);
}
