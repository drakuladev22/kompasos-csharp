using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Analytics;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC v2 Faza 7 — Davranış-cüt qaydası. Python <c>pair_correlation.py::PairBehaviorCorrelationRule</c>
/// köçürməsi. <b>SORĞU LAQEYDDİR:</b> <see cref="IPairCheckInHistoryReader"/> yalnız
/// <see cref="EvaluateAsync"/> dedikdə çağırılır — hər sessiyada çəkiləcək N² müqayisəsi ağır iş.
/// <para>
/// <b>Pəncərə <see cref="IPairCorrelationLimits.GetWindowDaysAsync"/>-dən gəlir</b> (davranış
/// baz xətti ilə eyni açar) — Root pəncərəni genişləndirəndə hər iki sual birlikdə dəyişir.
/// </para>
/// </summary>
public sealed class PairCorrelationUseCase
{
    private readonly IPairCheckInHistoryReader _history;
    private readonly IPairCorrelationLimits _limits;
    private readonly IServerClock _clock;

    public PairCorrelationUseCase(
        IPairCheckInHistoryReader history,
        IPairCorrelationLimits limits,
        IServerClock clock)
    {
        _history = history;
        _limits = limits;
        _clock = clock;
    }

    public async Task<IReadOnlyList<PairCorrelationFinding>> EvaluateAsync(
        Guid tenantId, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var settings = await _limits.LoadAsync(tenantId, ct).ConfigureAwait(false);
        // Pəncərə DÜNƏNlə bitir, BUGÜNÜ ehtiva etmir — natamam gün statistikanı təhrif etməsin.
        var until = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-1);
        var since = until.AddDays(-Math.Max(0, settings.WindowDays - 1));
        var observations = await _history.ListCheckInsAsync(tenantId, since, until, ct).ConfigureAwait(false);
        return PairCorrelationAnalyzer.FindPairs(observations,
            settings.MinSharedDays, settings.SyncMinutes, settings.CorrelationThresholdPercent);
    }
}

public sealed record PairCorrelationSettings(
    int CorrelationThresholdPercent,
    int MinSharedDays,
    int SyncMinutes,
    int WindowDays);

public interface IPairCheckInHistoryReader
{
    Task<IReadOnlyList<EmployeeDailyCheckIn>> ListCheckInsAsync(
        Guid tenantId, DateOnly since, DateOnly until, CancellationToken ct = default);
}

public interface IPairCorrelationLimits
{
    Task<PairCorrelationSettings> LoadAsync(Guid tenantId, CancellationToken ct = default);
}
