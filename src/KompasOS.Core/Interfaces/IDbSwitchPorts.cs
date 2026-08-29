using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Infrastructure;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC bölmə 2 — endpoint kataloqu portu.</summary>
public interface IDbEndpointRepository
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<DbEndpoint>> ListAsync(Guid tenantId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<DbEndpoint?> GetActiveAsync(Guid tenantId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(DbEndpoint endpoint, CancellationToken ct = default);
}

/// <summary>SPEC bölmə 2 — miqrasiya orkestratorunun infrastruktur portları.</summary>
public interface IDatabaseMigrator
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<string> ChecksumAsync(DbEndpoint endpoint, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task CopyAsync(DbEndpoint source, DbEndpoint destination, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SwitchActiveAsync(DbEndpoint destination, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task RollbackAsync(DbEndpoint source, string reason, CancellationToken ct = default);
}

/// <summary>SPEC bölmə 2 — read-only rejimi (miqrasiya zamanı bağlanır, hər halda açılır).</summary>
public interface IReadOnlyModeController
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<bool> IsReadOnlyAsync(Guid tenantId, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task EnterReadOnlyAsync(Guid tenantId, string reason, CancellationToken ct = default);
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task LeaveReadOnlyAsync(Guid tenantId, CancellationToken ct = default);
}

/// <summary>SPEC bölmə 2 — offline bufer boşaltma portu.</summary>
public interface IOfflineBufferDrain
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<int> PendingCountAsync(Guid tenantId, CancellationToken ct = default);
    /// <summary>Bufer boşaldılır; qaytarılan dəyər `remaining` — 0 = tam boşalma.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<int> FlushAsync(Guid tenantId, CancellationToken ct = default);
}

/// <summary>SPEC bölmə 2 — miqrasiya hadisələri jurnalı.</summary>
public interface IMigrationEventLog
{
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<Guid> StartAsync(
        Guid tenantId, Guid initiatedBy, DbEndpoint source, DbEndpoint destination,
        DateTimeOffset windowStartUtc, CancellationToken ct = default);

    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task FinishAsync(
        Guid eventId, MigrationStatus status, ChecksumPair? checksums, bool bufferFlushed,
        bool rolledBack, string? rollbackReason, DateTimeOffset windowEndUtc,
        CancellationToken ct = default);

    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<MigrationEventRow>> HistoryAsync(Guid tenantId, CancellationToken ct = default);
}

public sealed record MigrationEventRow(
    Guid EventId, DateTimeOffset StartedAtUtc, DateTimeOffset? EndedAtUtc,
    DbEndpointKind Source, DbEndpointKind Destination, MigrationStatus Status, string? RollbackReason);
