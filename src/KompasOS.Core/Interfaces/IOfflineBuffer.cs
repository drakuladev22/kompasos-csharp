using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Python `infrastructure/offline/sync.py` ekvivalenti — CLAUDE.md `data-sync-agent`-in
/// əsas tələbi. Kompas satış mağazalarında internet arabir düşür; kritik yazılar (attendance,
/// fine issuance, sales points) yerli SQLite-ə queue olunur və online olanda drain edilir.
///
/// **Design:** append-only queue, hər yazı JSON payload + hədəf endpoint + timestamp.
/// Drain zamanı ardıcıllıq qorunur (order-of-arrival); hər yazının uğur/uğursuzluq statusu
/// yenilənir; uğurlu drainlərdən sonra sıxılma (VACUUM) periodikdir.
/// </summary>
public interface IOfflineBuffer
{
    /// <summary>Yazını queue-yə əlavə et. Offline/online fərq etmir — həmişə əvvəl buffer.</summary>
    Task<long> EnqueueAsync(
        Guid tenantId,
        string operationType,
        string payloadJson,
        CancellationToken cancellationToken = default);

    /// <summary>Pending (sync olunmamış) yazıları oxu. Drain worker istifadə edir.</summary>
    Task<IReadOnlyList<BufferedOperation>> ListPendingAsync(
        int limit = 100,
        CancellationToken cancellationToken = default);

    /// <summary>Yazını uğurlu sync-ə qeyd et.</summary>
    Task MarkSyncedAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Sync uğursuz oldu — cəhd sayğacı artır, sonrakı drain-də yenidən götürülür.</summary>
    Task MarkFailedAsync(long id, string error, CancellationToken cancellationToken = default);

    /// <summary>Cari queue statistikası — UI göstərici üçün.</summary>
    Task<OfflineBufferStats> GetStatsAsync(CancellationToken cancellationToken = default);
}

public sealed record BufferedOperation(
    long Id,
    Guid TenantId,
    string OperationType,
    string PayloadJson,
    DateTimeOffset EnqueuedAtUtc,
    int AttemptCount,
    string? LastError);

public sealed record OfflineBufferStats(
    int PendingCount,
    int FailedCount,
    DateTimeOffset? OldestPendingAtUtc);
