using System;

namespace KompasOS.Core.Domain.Jobs;

/// <summary>SPEC Faza 11 — İşin GUI axını üçün təhlükəlilik dərəcəsi. Defoltu YOXDUR.</summary>
public enum JobWeight
{
    Light = 0,
    Heavy = 1,
}

/// <summary>SPEC Faza 11 — İşin slot ritmi. Yalnız gündə və ya saatda; digər variantlar
/// unikal açarı yaradarkən yarış yaradar.</summary>
public enum JobCadence
{
    Daily = 0,
    Hourly = 1,
}

/// <summary>Bir işin bir çağırışdakı nəticəsi.</summary>
public enum JobOutcomeState
{
    Succeeded = 0,
    Failed = 1,
    /// <summary>İcarə alınmadı (başqa instansiya, tamamlanmış slot, cəhd tavanı).</summary>
    NotAcquired = 2,
    /// <summary>Ağır iş, çağırış «yalnız yüngül» rejimindədir (GUI axını).</summary>
    SkippedHeavy = 3,
    Disabled = 4,
}

/// <summary>İşə ötürülən kontekst. <see cref="Now"/> və <see cref="ScheduledFor"/> AYRIDIR
/// — gecikmiş icrada birincisi 09:12, ikincisi 03:00-dır.</summary>
public sealed record JobExecutionContext(
    Guid TenantId,
    string JobKey,
    DateTimeOffset ScheduledFor,
    DateTimeOffset Now);

/// <summary>Reyestrdəki bir iş. <see cref="Weight"/> və <see cref="Cadence"/> DEFOLTSUZDUR.</summary>
public sealed record ScheduledJob(
    string Key,
    Func<JobExecutionContext, System.Threading.CancellationToken, System.Threading.Tasks.Task<string?>> Handler,
    JobCadence Cadence,
    JobWeight Weight,
    bool Enabled = true)
{
    public bool IsHeavy => Weight == JobWeight.Heavy;
}

/// <summary>Bir işin bir çağırışdakı nəticəsi.</summary>
public sealed record JobOutcome(
    string JobKey,
    DateTimeOffset ScheduledFor,
    JobOutcomeState State,
    string? Detail = null,
    string? ErrorAz = null)
{
    public bool WasExecuted => State is JobOutcomeState.Succeeded or JobOutcomeState.Failed;
}
