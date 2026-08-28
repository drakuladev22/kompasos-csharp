using System;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.Infrastructure;

/// <summary>SPEC bölmə 2 — hibrid baza endpoint tipi.</summary>
public enum DbEndpointKind
{
    /// <summary>Supabase / bulud PostgreSQL.</summary>
    Cloud = 0,
    /// <summary>Özünə-host PostgreSQL (şirkət daxili server).</summary>
    PrivateServer = 1,
}

/// <summary>SPEC bölmə 2 — miqrasiyanın 7 fazası. Sıra sabitdir.</summary>
public enum MigrationPhase
{
    OpenWindow = 0,
    DrainBuffer = 1,
    PreflightChecksum = 2,
    CopyData = 3,
    PostflightChecksum = 4,
    SwitchConnection = 5,
    CloseWindow = 6,
}

public enum MigrationStatus
{
    InProgress = 0,
    Completed = 1,
    RolledBack = 2,
    /// <summary>Rollback-in özü uğursuz olub — ən pis hal, `_error_log.critical`.</summary>
    Failed = 3,
}

/// <summary>SPEC bölmə 2 — endpoint kataloqu (Cloud + Private Server sətirləri, audit üçün).</summary>
public sealed record DbEndpoint(
    Guid Id,
    Guid TenantId,
    DbEndpointKind Kind,
    string DisplayName,
    /// <summary>Bağlantı sətrinin MASKALANMIŞ formasını daşıyır (parol yoxdur). Plain sətir Infrastructure-də.</summary>
    string MaskedConnectionString,
    bool IsActive,
    DateTimeOffset CreatedAtUtc);

/// <summary>Miqrasiya planı — mənbə/hədəf endpoint + pəncərə/gözləmə vaxtı.</summary>
public sealed record MigrationPlan(
    DbEndpoint Source,
    DbEndpoint Destination,
    int WindowMinutes,
    int DrainTimeoutSeconds)
{
    public static MigrationPlan Create(DbEndpoint source, DbEndpoint destination, int windowMinutes, int drainTimeoutSeconds)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (destination is null) throw new ArgumentNullException(nameof(destination));
        if (source.Id == destination.Id)
            throw new InvalidOperationException("Mənbə və hədəf endpoint eyni ola bilməz.");
        if (windowMinutes <= 0)
            throw new ArgumentOutOfRangeException(nameof(windowMinutes), "Texniki fasilə müsbət dəqiqə olmalıdır.");
        if (drainTimeoutSeconds < 0)
            throw new ArgumentOutOfRangeException(nameof(drainTimeoutSeconds));
        return new MigrationPlan(source, destination, windowMinutes, drainTimeoutSeconds);
    }
}

/// <summary>SPEC bölmə 2 — texniki fasilə pəncərəsi.</summary>
public sealed class MaintenanceWindow
{
    public MaintenanceWindow(DateTimeOffset openedAtUtc, int maxMinutes)
    {
        if (openedAtUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("UTC olmalıdır.", nameof(openedAtUtc));
        if (maxMinutes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxMinutes));
        OpenedAtUtc = openedAtUtc;
        MaxMinutes = maxMinutes;
    }

    public DateTimeOffset OpenedAtUtc { get; }
    public int MaxMinutes { get; }

    public bool IsExpired(DateTimeOffset nowUtc) =>
        (nowUtc - OpenedAtUtc).TotalMinutes > MaxMinutes;
}

public sealed record ChecksumPair(string? Preflight = null, string? Postflight = null)
{
    public bool Matched => Preflight is not null && Preflight == Postflight;
}

/// <summary>SPEC bölmə 2 — Miqrasiya hesabatı (audit + ekran).</summary>
public sealed class MigrationReport
{
    public MigrationReport(MigrationPlan plan)
    {
        Plan = plan;
        Status = MigrationStatus.InProgress;
        CompletedPhases = new List<MigrationPhase>();
    }

    public MigrationPlan Plan { get; }
    public MigrationStatus Status { get; internal set; }
    public List<MigrationPhase> CompletedPhases { get; }
    public MigrationPhase? FailedPhase { get; internal set; }
    public ChecksumPair? Checksums { get; internal set; }
    public bool BufferFlushed { get; internal set; }
    public string? RollbackReason { get; internal set; }
    public Guid? EventId { get; internal set; }

    public bool Succeeded => Status == MigrationStatus.Completed;

    /// <summary>«İndi hardayam?» sualına ekran cavabı — uğursuzluqda MƏNBƏ qalır.</summary>
    public DbEndpoint ActiveTargetAfter => Succeeded ? Plan.Destination : Plan.Source;
}
