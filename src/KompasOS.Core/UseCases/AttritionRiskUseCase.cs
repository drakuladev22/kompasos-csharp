using KompasOS.Core.Interfaces;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Analytics;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 9 #21 — İşdən çıxma riski hesablanması və bildiriş axını.
/// Python <c>attrition_risk.py</c> köçürməsi.
/// <para>
/// <b>BİLDİRİŞ SIRASI (məcburi):</b> ƏVVƏLCƏ Store Manager (mağazanın gündəlik idarəçisi),
/// SONRA HR_Admin broadcast — bax modul başlığı. Sıra test-lə təsdiqlənir.
/// </para>
/// <para>
/// <b>TƏKRAR BİLDİRİŞİN QARŞISI (dedupe):</b> əlavə DB sütunu yaradılmır — dünənki bal cari
/// hədddən ARTIQ yuxarı idisə (işçi ARTIQ yüksək risk vəziyyətindədir), yenidən bildiriş
/// GÖNDƏRİLMİR. Yalnız aşağıdan yuxarıya keçiddə bildiriş çıxır.
/// </para>
/// <para>
/// <b>AUDİT AQREQAT SƏTİRDİR:</b> 235 işçi üçün 235 sətir DEYİL — bir tənzimlənmiş cəm sətri.
/// </para>
/// </summary>
public sealed class AttritionRiskUseCase
{
    private readonly IAttritionSignalProvider _signals;
    private readonly IAttritionRiskScoreRepository _scores;
    private readonly IAttritionRiskNotifier _notifier;
    private readonly IAttritionRiskLimits _limits;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public AttritionRiskUseCase(
        IAttritionSignalProvider signals,
        IAttritionRiskScoreRepository scores,
        IAttritionRiskNotifier notifier,
        IAttritionRiskLimits limits,
        IServerClock clock,
        IAuditLog audit,
        IPermissionService permissions)
    {
        _signals = signals;
        _scores = scores;
        _notifier = notifier;
        _limits = limits;
        _clock = clock;
        _audit = audit;
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
    }

    /// <summary>
    /// #61 — <c>can_view_attrition_risk</c> qapısı.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> flag kataloqda vardı, heç bir kod ona baxmırdı və use-case-i çağıran
    /// ekran da yox idi. İşdən çıxma riski balı işçi haqqında HƏSSAS qiymətdir — «kimin görə
    /// bilməsi» sualı boş qalmışdı.
    /// </para>
    /// </summary>
    private readonly IPermissionService _permissions;

    /// <summary>
    /// Ekran üçün cari bal siyahısı. Səlahiyyət yoxdursa AÇIQ istisna atılır (fail-closed) —
    /// boş siyahı «heç kim riskli deyil» kimi oxunardı və bu, yalan təsəlli olardı.
    /// </summary>
    public async Task<IReadOnlyList<AttritionRiskScore>> ListScoresAsync(
        TenantScope scope, Guid actorId, CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        await RequireAsync(scope, actorId, ct).ConfigureAwait(false);
        return await _scores.ListLatestForTenantAsync(scope, ct).ConfigureAwait(false);
    }

    /// <summary>Ekranın «yenidən hesabla» düyməsi — eyni qapıdan keçir.</summary>
    public async Task<AttritionRecalculationReport> RecalculateAllAsync(
        TenantScope scope, Guid actorId, CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        await RequireAsync(scope, actorId, ct).ConfigureAwait(false);
        return await RecalculateAllAsync(scope.TenantId, ct).ConfigureAwait(false);
    }

    private async Task RequireAsync(TenantScope scope, Guid actorId, CancellationToken ct)
    {
        if (await _permissions
            .HasPermissionAsync(scope, actorId, Permission.CanViewAttritionRisk, ct)
            .ConfigureAwait(false)) return;

        await _audit.WriteAsync("attrition.view.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException(
            "İşdən çıxma riski üçün `can_view_attrition_risk` icazəsi tələb olunur.");
    }

    public async Task<AttritionRecalculationReport> RecalculateAllAsync(
        Guid tenantId, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var weights = await _limits.GetWeightsAsync(tenantId, ct).ConfigureAwait(false);
        var monthlyLeaveLimit = await _limits.GetMonthlyLeaveMinutesLimitAsync(tenantId, ct).ConfigureAwait(false);
        var asOf = DateOnly.FromDateTime(now.UtcDateTime);

        var scope = TenantScope.Create(tenantId);
        var rawSignals = await _signals.ListSignalsAsync(scope, weights.WindowMonths, asOf, ct).ConfigureAwait(false);
        int updated = 0, highRisk = 0, notified = 0;

        foreach (var signal in rawSignals)
        {
            // DÜNƏNKİ bal YENİ sətir YAZILMAZDAN ƏVVƏL oxunur (bax modul başlığı — bant saxlanılmır).
            var previous = await _scores.GetLatestForEmployeeAsync(scope, signal.EmployeeId, ct).ConfigureAwait(false);
            var result = AttritionRiskCalculator.Calculate(signal, weights, monthlyLeaveLimit, asOf);

            await _scores.SaveAsync(scope,
                new AttritionRiskScore(tenantId, signal.EmployeeId, result.Score, asOf, now, result.Factors),
                ct).ConfigureAwait(false);
            updated++;

            if (result.IsHighRisk)
            {
                highRisk++;
                var alreadyNotified = previous is not null && previous.Score >= weights.HighRiskThreshold;
                if (!alreadyNotified)
                {
                    await NotifyHighRiskAsync(tenantId, signal, result, ct).ConfigureAwait(false);
                    notified++;
                }
            }
        }

        // AQREQAT audit sətri (attrition_risk.py başlığı: 235 işçi üçün 1 sətir).
        await _audit.WriteAsync(
            $"attrition.scores.recalculated:{updated}:{highRisk}:{notified}:{weights.WindowMonths}", subjectId: null, scope, ct).ConfigureAwait(false);

        return new AttritionRecalculationReport(tenantId, now, weights.WindowMonths, updated, highRisk, notified);
    }

    private async Task NotifyHighRiskAsync(
        Guid tenantId, EmployeeAttritionSignals signal, AttritionScoreResult result,
        CancellationToken ct)
    {
        // 1) ƏVVƏLCƏ Store Manager (bax modul başlığı — sıra test olunur).
        if (signal.StoreId.HasValue)
            await _notifier.NotifyStoreManagerAsync(tenantId, signal.StoreId.Value, signal.EmployeeId, result, ct)
                .ConfigureAwait(false);
        // 2) SONRA HR_Admin broadcast.
        await _notifier.NotifyHrAdminBroadcastAsync(tenantId, signal.EmployeeId, result, ct).ConfigureAwait(false);
    }
}

public sealed record AttritionRecalculationReport(
    Guid TenantId, DateTimeOffset StartedAt, int WindowMonths,
    int EmployeesUpdated, int HighRiskCount, int NotificationsSent);

public interface IAttritionSignalProvider
{
    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<EmployeeAttritionSignals>> ListSignalsAsync(
        Guid tenantId, int windowMonths, DateOnly asOf, CancellationToken ct = default);

    /// <summary>Tenant-scope-lu attrition xam siqnalları — hər JOIN-də <c>tenant_id</c> filter.</summary>
    Task<IReadOnlyList<EmployeeAttritionSignals>> ListSignalsAsync(
        TenantScope tenantScope, int windowMonths, DateOnly asOf, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        var tid = tenantScope?.IsRoot == true ? Guid.Empty : tenantScope!.TenantId;
        return ListSignalsAsync(tid, windowMonths, asOf, ct);
#pragma warning restore CS0618
    }
}

public interface IAttritionRiskScoreRepository
{
    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<AttritionRiskScore?> GetLatestForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task SaveAsync(AttritionRiskScore score, CancellationToken ct = default);

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<AttritionRiskScore>> ListLatestForTenantAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Tenant-scope-lu ən son bal oxusu.</summary>
    Task<AttritionRiskScore?> GetLatestForEmployeeAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        var tid = tenantScope?.IsRoot == true ? Guid.Empty : tenantScope!.TenantId;
        return GetLatestForEmployeeAsync(tid, employeeId, ct);
#pragma warning restore CS0618
    }

    /// <summary>Tenant-scope-lu yazma — <c>AssertTenantMatch</c> cross-tenant fail-closed.</summary>
    Task SaveAsync(TenantScope tenantScope, AttritionRiskScore score, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveAsync(score, ct);
#pragma warning restore CS0618
    }

    /// <summary>Tenant-scope-lu list — Root scope halında bütün tenant-lər.</summary>
    Task<IReadOnlyList<AttritionRiskScore>> ListLatestForTenantAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        var tid = tenantScope?.IsRoot == true ? Guid.Empty : tenantScope!.TenantId;
        return ListLatestForTenantAsync(tid, ct);
#pragma warning restore CS0618
    }
}

/// <summary>
/// <b>İKİ AYRICA metod (bir "notify" DEYİL):</b> mağaza meneceri şəxsi bildirişdir,
/// HR_Admin isə broadcast — test sıranı təsdiqləmək üçün iki fərqli çağırışa ehtiyac duyur.
/// </summary>
public interface IAttritionRiskNotifier
{
    Task NotifyStoreManagerAsync(Guid tenantId, Guid storeId, Guid employeeId,
        AttritionScoreResult result, CancellationToken ct = default);
    Task NotifyHrAdminBroadcastAsync(Guid tenantId, Guid employeeId,
        AttritionScoreResult result, CancellationToken ct = default);
}

public interface IAttritionRiskLimits
{
    Task<AttritionWeights> GetWeightsAsync(Guid tenantId, CancellationToken ct = default);
    Task<int> GetMonthlyLeaveMinutesLimitAsync(Guid tenantId, CancellationToken ct = default);
}
