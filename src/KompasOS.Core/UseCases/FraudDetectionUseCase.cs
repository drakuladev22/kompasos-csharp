using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC V2 — dubblik işçi (üz-embedding oxşarlığı ilə) və iki-nəfərlik collusion.
/// </summary>
public sealed class FraudDetectionUseCase
{
    private readonly IEmbeddingStore _embeddings;
    private readonly IBehaviorStore _behavior;
    private readonly IAuditLog _audit;
    private readonly double _duplicateThreshold;
    private readonly double _collusionThreshold;

    public FraudDetectionUseCase(
        IEmbeddingStore embeddings,
        IBehaviorStore behavior,
        IAuditLog audit,
        double duplicateThreshold = 0.85,
        double collusionThreshold = 0.75)
    {
        _embeddings = embeddings;
        _behavior = behavior;
        _audit = audit;
        _duplicateThreshold = duplicateThreshold;
        _collusionThreshold = collusionThreshold;
    }

    /// <summary>
    /// Verilmiş embedding-ə çox oxşar başqa aktiv işçilər axtar (dubblik hesabı əlaməti).
    /// </summary>
    public async Task<IReadOnlyList<DuplicateCandidate>> FindDuplicatesAsync(float[] probe, CancellationToken ct = default)
    {
        var results = new List<DuplicateCandidate>();
        await foreach (var pair in _embeddings.EnumerateActiveAsync(ct).ConfigureAwait(false))
        {
            var sim = Cosine(probe, pair.Embedding);
            if (sim >= _duplicateThreshold)
                results.Add(new DuplicateCandidate(pair.EmployeeId, sim));
        }
        if (results.Count > 0)
            await _audit.WriteAsync($"fraud.duplicate:{results.Count}_matches", null, TenantScope.Root, ct).ConfigureAwait(false);
        return results;
    }

    /// <summary>
    /// İki işçinin davranış modellərini müqayisə et (collusion əlaməti).
    /// </summary>
    public async Task<CollusionScore?> ScoreCollusionAsync(Guid a, Guid b, CancellationToken ct = default)
    {
        var behaviorA = await _behavior.GetBaselineAsync(a, ct).ConfigureAwait(false);
        var behaviorB = await _behavior.GetBaselineAsync(b, ct).ConfigureAwait(false);
        if (behaviorA is null || behaviorB is null) return null;
        var correlation = PearsonCorrelation(behaviorA, behaviorB);
        var flagged = correlation >= _collusionThreshold;
        if (flagged)
            await _audit.WriteAsync($"fraud.collusion_flagged:{a}:{b}:{correlation:F3}", null, TenantScope.Root, ct).ConfigureAwait(false);
        return new CollusionScore(a, b, correlation, flagged);
    }

    private static double Cosine(float[] a, float[] b)
    {
        if (a.Length != b.Length) return 0;
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return dot / (Math.Sqrt(na) * Math.Sqrt(nb) + 1e-9);
    }

    private static double PearsonCorrelation(double[] x, double[] y)
    {
        if (x.Length != y.Length || x.Length < 2) return 0;
        double meanX = 0, meanY = 0;
        for (var i = 0; i < x.Length; i++) { meanX += x[i]; meanY += y[i]; }
        meanX /= x.Length; meanY /= y.Length;
        double num = 0, sumX2 = 0, sumY2 = 0;
        for (var i = 0; i < x.Length; i++)
        {
            var dx = x[i] - meanX; var dy = y[i] - meanY;
            num += dx * dy; sumX2 += dx * dx; sumY2 += dy * dy;
        }
        return num / (Math.Sqrt(sumX2 * sumY2) + 1e-9);
    }
}

public sealed record DuplicateCandidate(Guid EmployeeId, double Similarity);
public sealed record CollusionScore(Guid EmployeeA, Guid EmployeeB, double Correlation, bool FlaggedForReview);

public interface IEmbeddingStore
{
    IAsyncEnumerable<EmbeddingRow> EnumerateActiveAsync(CancellationToken cancellationToken = default);
}

public sealed record EmbeddingRow(Guid EmployeeId, float[] Embedding);

public interface IBehaviorStore
{
    Task<double[]?> GetBaselineAsync(Guid employeeId, CancellationToken cancellationToken = default);
}
