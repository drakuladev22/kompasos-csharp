using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Infrastructure.FaceControl;

/// <summary>
/// CSHARP-3 baseline üçün <see cref="IFaceState"/>-in in-memory impl-i.
/// Real Supabase impl (<c>SupabaseFaceState</c>) `kompasos.employees.face_embedding`
/// (AES-256-GCM ilə şifrələnmiş) və `kompasos.face_verification_log` üzərindən işləyəcək —
/// sonrakı iterasiyada.
/// </summary>
public sealed class InMemoryFaceState : IFaceState
{
    private readonly ConcurrentDictionary<Guid, State> _map = new();

    public Task<FaceStateSnapshot> GetAsync(Guid employeeId, CancellationToken cancellationToken = default)
    {
        var s = _map.GetOrAdd(employeeId, _ => new State());
        return Task.FromResult(new FaceStateSnapshot(s.ConsecutiveMismatches, s.DailyFailCount, s.LockedUntilUtc));
    }

    public Task<float[]?> GetReferenceEmbeddingAsync(Guid employeeId, CancellationToken cancellationToken = default)
    {
        var s = _map.GetOrAdd(employeeId, _ => new State());
        return Task.FromResult(s.Reference);
    }

    public Task OnMatchAsync(Guid employeeId, double similarity, CancellationToken cancellationToken = default)
    {
        var s = _map.GetOrAdd(employeeId, _ => new State());
        s.ConsecutiveMismatches = 0;
        s.LockedUntilUtc = null;
        return Task.CompletedTask;
    }

    public Task<int> OnMismatchAsync(Guid employeeId, double similarity, CancellationToken cancellationToken = default)
    {
        var s = _map.GetOrAdd(employeeId, _ => new State());
        Interlocked.Increment(ref s.ConsecutiveMismatches);
        Interlocked.Increment(ref s.DailyFailCount);
        return Task.FromResult(s.ConsecutiveMismatches);
    }

    /// <summary>Test/debug üçün — reference embedding qoymağa imkan verir.</summary>
    public void SetReference(Guid employeeId, float[]? reference)
    {
        var s = _map.GetOrAdd(employeeId, _ => new State());
        s.Reference = reference;
    }

    private sealed class State
    {
        public int ConsecutiveMismatches;
        public int DailyFailCount;
        public DateTimeOffset? LockedUntilUtc;
        public float[]? Reference;
    }
}
