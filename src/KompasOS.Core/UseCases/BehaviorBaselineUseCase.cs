using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Analytics;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 5 #8 — Davranış baz xəttinin gecəlik yenidən-hesablanması.
/// Python <c>behavior_baseline.py::BehaviorBaselineUseCase</c> köçürməsi.
/// <para>
/// <b>YALNIZ ƏN AZI BİR MÜŞAHİDƏSİ OLAN İŞÇİLƏR YAZILIR:</b> məzuniyyətdə olan işçinin köhnə
/// etibarlı baz xətti sıfırla əvəz edilmir (yazılıdı ≠ etibarlıdır).
/// </para>
/// <para>
/// <b>PƏNCƏRƏ DÜNƏNlə bitir, bugünü DAXİL ETMİR:</b> bugünkü giriş bu baz xəttiylə müqayisə
/// ediləcək — özü öz ortasını "normallaşdırsaydı", kəskin sapma görünməz qalardı.
/// </para>
/// <para>
/// <b>AUDİT AQREQAT SƏTİRDİR</b> (235 işçi üçün 235 ayrı sətir DEYİL) — planlaşdırılmış işin
/// yükünü azaltmaq üçün. Naxış <c>attrition_risk.py</c>-dakı ilə eyni.
/// </para>
/// </summary>
public sealed class BehaviorBaselineUseCase
{
    private readonly ICheckInHistoryReader _history;
    private readonly IBehaviorBaselineRepository _baselines;
    private readonly IBehaviorBaselineLimits _limits;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public BehaviorBaselineUseCase(
        ICheckInHistoryReader history,
        IBehaviorBaselineRepository baselines,
        IBehaviorBaselineLimits limits,
        IServerClock clock,
        IAuditLog audit)
    {
        _history = history;
        _baselines = baselines;
        _limits = limits;
        _clock = clock;
        _audit = audit;
    }

    public async Task<BaselineRecalculationReport> RecalculateAllAsync(
        Guid tenantId, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var windowDays = await _limits.GetWindowDaysAsync(tenantId, ct).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var until = today.AddDays(-1);
        var since = until.AddDays(-Math.Max(0, windowDays - 1));

        var scope = TenantScope.Create(tenantId);
        var observations = await _history.ListCheckInsAsync(scope, since, until, ct).ConfigureAwait(false);
        var grouped = observations.GroupBy(o => o.EmployeeId);

        var updated = 0;
        foreach (var group in grouped)
        {
            var minutes = group.Select(o => o.LocalMinutesSinceMidnight).ToList();
            if (minutes.Count == 0) continue;   // qorunma — GroupBy onsuz da boş verməz
            var avg = minutes.Average();
            var stddev = minutes.Count > 1 ? StandardDeviation(minutes, avg) : 0d;
            var baseline = new BehaviorBaseline(
                tenantId, group.Key, avg, stddev, minutes.Count, now);
            await _baselines.SaveAsync(scope, baseline, ct).ConfigureAwait(false);
            updated++;
        }

        await _audit.WriteAsync(
            $"behavior.baseline.recalculated:{updated}:{windowDays}", subjectId: null, TenantScope.Root, ct).ConfigureAwait(false);

        return new BaselineRecalculationReport(tenantId, now, windowDays, since, until, updated);
    }

    /// <summary>Sample standart kənarlaşması (N-1 bölənli) — Python <c>statistics.stdev</c> ilə eyni.</summary>
    private static double StandardDeviation(IReadOnlyCollection<double> values, double mean)
    {
        var sumSq = 0d;
        foreach (var v in values) { var d = v - mean; sumSq += d * d; }
        return Math.Sqrt(sumSq / (values.Count - 1));
    }
}

public sealed record BaselineRecalculationReport(
    Guid TenantId, DateTimeOffset StartedAt, int WindowDays,
    DateOnly Since, DateOnly Until, int EmployeesUpdated);

public interface IBehaviorBaselineRepository
{
    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task SaveAsync(BehaviorBaseline baseline, CancellationToken ct = default);

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<BehaviorBaseline>> ListForTenantAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Tenant-scope-lu yazma — <c>AssertTenantMatch</c> ilə cross-tenant fail-closed.</summary>
    Task SaveAsync(TenantScope tenantScope, BehaviorBaseline baseline, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveAsync(baseline, ct);
#pragma warning restore CS0618
    }

    /// <summary>Tenant-scope-lu list — Root scope halında bütün tenant-lər.</summary>
    Task<IReadOnlyList<BehaviorBaseline>> ListForTenantAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        var tid = tenantScope?.IsRoot == true ? Guid.Empty : tenantScope!.TenantId;
        return ListForTenantAsync(tid, ct);
#pragma warning restore CS0618
    }
}

public interface ICheckInHistoryReader
{
    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<CheckInObservation>> ListCheckInsAsync(
        Guid tenantId, DateOnly since, DateOnly until, CancellationToken ct = default);

    /// <summary>Tenant-scope-lu check-in tarixçəsi — bağlantı GUC + WHERE NULL-OR-match.</summary>
    Task<IReadOnlyList<CheckInObservation>> ListCheckInsAsync(
        TenantScope tenantScope, DateOnly since, DateOnly until, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        var tid = tenantScope?.IsRoot == true ? Guid.Empty : tenantScope!.TenantId;
        return ListCheckInsAsync(tid, since, until, ct);
#pragma warning restore CS0618
    }
}

public interface IBehaviorBaselineLimits
{
    Task<int> GetWindowDaysAsync(Guid tenantId, CancellationToken ct = default);
}
