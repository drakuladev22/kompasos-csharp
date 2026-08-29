using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Infrastructure;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC bölmə 2 — endpoint kataloqu portu.</summary>
public interface IDbEndpointRepository
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<DbEndpoint>> ListAsync(Guid tenantId, CancellationToken ct = default);

    Task<IReadOnlyList<DbEndpoint>> ListAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListAsync(tenantScope?.TenantId ?? Guid.Empty, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<DbEndpoint?> GetActiveAsync(Guid tenantId, CancellationToken ct = default);

    Task<DbEndpoint?> GetActiveAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetActiveAsync(tenantScope?.TenantId ?? Guid.Empty, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    Task SaveAsync(DbEndpoint endpoint, CancellationToken ct = default);

    Task SaveAsync(TenantScope tenantScope, DbEndpoint endpoint, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveAsync(endpoint, ct);
#pragma warning restore CS0618
    }
}

/// <summary>
/// SPEC bölmə 2 — miqrasiya orkestratorunun infrastruktur portları.
/// <para>
/// <b>Wave 9 Batch B qeydi:</b> checksum/copy/switch/rollback DB-fiziki
/// əməliyyatlardır — DbEndpoint aqreqatı özündə TenantId daşıyır. TenantScope overload-u
/// çağırışın kontekstində Master aktoru olduğunu təsdiqləyir.
/// </para>
/// </summary>
public interface IDatabaseMigrator
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<string> ChecksumAsync(DbEndpoint endpoint, CancellationToken ct = default);

    Task<string> ChecksumAsync(TenantScope tenantScope, DbEndpoint endpoint, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ChecksumAsync(endpoint, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task CopyAsync(DbEndpoint source, DbEndpoint destination, CancellationToken ct = default);

    Task CopyAsync(TenantScope tenantScope, DbEndpoint source, DbEndpoint destination, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return CopyAsync(source, destination, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task SwitchActiveAsync(DbEndpoint destination, CancellationToken ct = default);

    Task SwitchActiveAsync(TenantScope tenantScope, DbEndpoint destination, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SwitchActiveAsync(destination, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task RollbackAsync(DbEndpoint source, string reason, CancellationToken ct = default);

    Task RollbackAsync(TenantScope tenantScope, DbEndpoint source, string reason, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return RollbackAsync(source, reason, ct);
#pragma warning restore CS0618
    }
}

/// <summary>SPEC bölmə 2 — read-only rejimi (miqrasiya zamanı bağlanır, hər halda açılır).</summary>
public interface IReadOnlyModeController
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<bool> IsReadOnlyAsync(Guid tenantId, CancellationToken ct = default);

    Task<bool> IsReadOnlyAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return IsReadOnlyAsync(tenantScope?.TenantId ?? Guid.Empty, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task EnterReadOnlyAsync(Guid tenantId, string reason, CancellationToken ct = default);

    Task EnterReadOnlyAsync(TenantScope tenantScope, string reason, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return EnterReadOnlyAsync(tenantScope?.TenantId ?? Guid.Empty, reason, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task LeaveReadOnlyAsync(Guid tenantId, CancellationToken ct = default);

    Task LeaveReadOnlyAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return LeaveReadOnlyAsync(tenantScope?.TenantId ?? Guid.Empty, ct);
#pragma warning restore CS0618
    }
}

/// <summary>SPEC bölmə 2 — offline bufer boşaltma portu.</summary>
public interface IOfflineBufferDrain
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<int> PendingCountAsync(Guid tenantId, CancellationToken ct = default);

    Task<int> PendingCountAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return PendingCountAsync(tenantScope?.TenantId ?? Guid.Empty, ct);
#pragma warning restore CS0618
    }

    /// <summary>Bufer boşaldılır; qaytarılan dəyər `remaining` — 0 = tam boşalma.</summary>
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<int> FlushAsync(Guid tenantId, CancellationToken ct = default);

    Task<int> FlushAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return FlushAsync(tenantScope?.TenantId ?? Guid.Empty, ct);
#pragma warning restore CS0618
    }
}

/// <summary>SPEC bölmə 2 — miqrasiya hadisələri jurnalı.</summary>
public interface IMigrationEventLog
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<Guid> StartAsync(
        Guid tenantId, Guid initiatedBy, DbEndpoint source, DbEndpoint destination,
        DateTimeOffset windowStartUtc, CancellationToken ct = default);

    Task<Guid> StartAsync(
        TenantScope tenantScope,
        Guid initiatedBy, DbEndpoint source, DbEndpoint destination,
        DateTimeOffset windowStartUtc, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return StartAsync(tenantScope?.TenantId ?? Guid.Empty, initiatedBy, source, destination, windowStartUtc, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task FinishAsync(
        Guid eventId, MigrationStatus status, ChecksumPair? checksums, bool bufferFlushed,
        bool rolledBack, string? rollbackReason, DateTimeOffset windowEndUtc,
        CancellationToken ct = default);

    Task FinishAsync(
        TenantScope tenantScope,
        Guid eventId, MigrationStatus status, ChecksumPair? checksums, bool bufferFlushed,
        bool rolledBack, string? rollbackReason, DateTimeOffset windowEndUtc,
        CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return FinishAsync(eventId, status, checksums, bufferFlushed, rolledBack, rollbackReason, windowEndUtc, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<MigrationEventRow>> HistoryAsync(Guid tenantId, CancellationToken ct = default);

    Task<IReadOnlyList<MigrationEventRow>> HistoryAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return HistoryAsync(tenantScope?.TenantId ?? Guid.Empty, ct);
#pragma warning restore CS0618
    }
}

public sealed record MigrationEventRow(
    Guid EventId, DateTimeOffset StartedAtUtc, DateTimeOffset? EndedAtUtc,
    DbEndpointKind Source, DbEndpointKind Destination, MigrationStatus Status, string? RollbackReason);
