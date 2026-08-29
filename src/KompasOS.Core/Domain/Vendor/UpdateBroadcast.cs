using System;

namespace KompasOS.Core.Domain.Vendor;

/// <summary>
/// SPEC bölmə 8 — Vendor tərəfindən bir tenant-a məcburi versiya yeniləməsi əmri.
/// <para>
/// <b>Force-restart vaxtı gələcəkdə olmalıdır:</b> əks halda kassa günortası çalışan zaman
/// UPS-siz reboot cəhdi ediləcək. Aşağı hədd 15 dəqiqədir — istifadəçiyə ekranda "15 dəqiqədən
/// sonra yenidən başlayacaq" bildirişi göstəriləcək qədər vaxt olmalıdır.
/// </para>
/// </summary>
public sealed class UpdateBroadcast : AggregateRoot
{
    public static readonly TimeSpan MinNoticePeriod = TimeSpan.FromMinutes(15);

    public UpdateBroadcast(
        Guid broadcastId, Guid tenantId, string targetVersion,
        DateTimeOffset issuedAt, DateTimeOffset forceRestartAt, Guid issuedBy)
    {
        RequireUtc(issuedAt, nameof(issuedAt));
        RequireUtc(forceRestartAt, nameof(forceRestartAt));
        if (string.IsNullOrWhiteSpace(targetVersion))
            throw new InvalidOperationException("Hədəf versiya boş ola bilməz.");
        if (forceRestartAt - issuedAt < MinNoticePeriod)
            throw new InvalidOperationException(
                $"Force-restart vaxtı verilmə anından minimum {MinNoticePeriod.TotalMinutes} dəqiqə sonra olmalıdır.");

        Id = broadcastId;
        TenantId = tenantId;
        TargetVersion = targetVersion;
        IssuedAt = issuedAt;
        ForceRestartAt = forceRestartAt;
        IssuedBy = issuedBy;

        RecordEvent(new UpdateBroadcastIssuedEvent(Id, TenantId, targetVersion, forceRestartAt, issuedAt));
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public string TargetVersion { get; }
    public DateTimeOffset IssuedAt { get; }
    public DateTimeOffset ForceRestartAt { get; }
    public Guid IssuedBy { get; }
    public DateTimeOffset? AcknowledgedAt { get; private set; }

    /// <summary>Tenant tərəfindən qəbul edildi qeydi. İDEMPOTENT.</summary>
    public void Acknowledge(DateTimeOffset ackAt)
    {
        RequireUtc(ackAt, nameof(ackAt));
        AcknowledgedAt ??= ackAt;
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

public sealed record UpdateBroadcastIssuedEvent(
    Guid BroadcastId, Guid TenantId, string TargetVersion,
    DateTimeOffset ForceRestartAt, DateTimeOffset OccurredAt) : IDomainEvent;
