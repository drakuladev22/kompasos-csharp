#pragma warning disable CS0618
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

public class FraudDetectionTests
{
    [Fact]
    public async Task Duplicate_IdenticalEmbedding_Flagged()
    {
        var v = new float[] { 0.1f, 0.2f, 0.3f, 0.4f };
        var id = Guid.NewGuid();
        var uc = new FraudDetectionUseCase(new SingleEmbedding(id, v), new NoBehavior(), new NoopAudit(), duplicateThreshold: 0.9);
        var d = await uc.FindDuplicatesAsync(v);
        Assert.Single(d);
        Assert.Equal(id, d[0].EmployeeId);
    }

    [Fact]
    public async Task Duplicate_DifferentEmbedding_NotFlagged()
    {
        var uc = new FraudDetectionUseCase(
            new SingleEmbedding(Guid.NewGuid(), new float[] { 1, 0, 0 }),
            new NoBehavior(), new NoopAudit(), duplicateThreshold: 0.9);
        var d = await uc.FindDuplicatesAsync(new float[] { 0, 1, 0 });
        Assert.Empty(d);
    }

    [Fact]
    public async Task Collusion_HighlyCorrelated_Flagged()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var uc = new FraudDetectionUseCase(new NoEmbedding(),
            new StaticBehavior(a, new double[] { 1, 2, 3, 4, 5 }, b, new double[] { 2, 4, 6, 8, 10 }),
            new NoopAudit(), collusionThreshold: 0.75);
        var r = await uc.ScoreCollusionAsync(a, b);
        Assert.NotNull(r);
        Assert.True(r!.Correlation > 0.99);
        Assert.True(r.FlaggedForReview);
    }

    private sealed class SingleEmbedding : IEmbeddingStore
    {
        private readonly EmbeddingRow _row;
        public SingleEmbedding(Guid id, float[] emb) => _row = new EmbeddingRow(id, emb);
        public async IAsyncEnumerable<EmbeddingRow> EnumerateActiveAsync([EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return _row;
            await Task.CompletedTask;
        }
    }
    private sealed class NoEmbedding : IEmbeddingStore
    {
        public async IAsyncEnumerable<EmbeddingRow> EnumerateActiveAsync([EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
    private sealed class NoBehavior : IBehaviorStore
    {
        public Task<double[]?> GetBaselineAsync(Guid id, CancellationToken ct = default) => Task.FromResult<double[]?>(null);
    }
    private sealed class StaticBehavior : IBehaviorStore
    {
        private readonly Dictionary<Guid, double[]> _map;
        public StaticBehavior(Guid a, double[] va, Guid b, double[] vb) => _map = new() { { a, va }, { b, vb } };
        public Task<double[]?> GetBaselineAsync(Guid id, CancellationToken ct = default) => Task.FromResult(_map.TryGetValue(id, out var v) ? v : null);
    }
    private sealed class NoopAudit : IAuditLog { public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask; }
}
