using System;

namespace KompasOS.Core.Domain.Vendor;

/// <summary>
/// SPEC bölmə 8 — Vendor-tərəfli tenant lisenziya statusu.
/// <para>
/// <b>Niyə <see cref="LicenseState"/>-dən AYRI enum:</b> müştəri tərəfdə hesablanan <c>LicenseStatus</c>
/// <c>expires_at</c>-dan törənir və <b>KillSwitched</b>-i bilmir (Root öz-özünə "kill-switch" edə bilməz —
/// bu vendor-tərəfli kateqoriyadır). <see cref="Grace"/> də vendor tərəfdə fərqli mənadadır: burada
/// müqavilə borcu / ödəniş gecikməsi, müştəri tərəfdə isə offline günlər.
/// </para>
/// </summary>
public enum TenantSubscriptionStatus
{
    Active = 0,
    Grace = 1,
    Expired = 2,
    Blocked = 3,
    KillSwitched = 4,
}

/// <summary>
/// SPEC bölmə 8 — Master License Panel-də bir tenant sətri.
/// <para>
/// <b>Aqreqat, dəyər obyekti deyil:</b> status keçidləri auditə düşən qərarlardır. Status keçidləri
/// <see cref="SetStatus"/> üzərindən gedir — hər dəyişiklik hadisə yayır.
/// </para>
/// <para>
/// <b>Müştəri tərəf oxuya bilməz:</b> bu aqreqat YALNIZ vendor DB-də canlıdır. Tenant tərəf
/// yalnız <c>ILicenseTenantRepository</c> vasitəsilə <c>license_tenants</c> proyeksiyasını görür.
/// </para>
/// </summary>
public sealed class TenantSubscription : AggregateRoot
{
    public const int MinReasonLength = 10;

    public TenantSubscription(
        Guid subscriptionId, Guid tenantId, string licenseKey,
        DateTimeOffset activationDate, DateTimeOffset nextCheckAt,
        int graceDays, TenantSubscriptionStatus status = TenantSubscriptionStatus.Active)
    {
        RequireUtc(activationDate, nameof(activationDate));
        RequireUtc(nextCheckAt, nameof(nextCheckAt));
        if (string.IsNullOrWhiteSpace(licenseKey))
            throw new InvalidOperationException("Lisenziya açarı boş ola bilməz.");
        if (graceDays < 0)
            throw new ArgumentOutOfRangeException(nameof(graceDays), "Güzəşt günləri mənfi ola bilməz.");

        Id = subscriptionId;
        TenantId = tenantId;
        LicenseKey = licenseKey;
        ActivationDate = activationDate;
        NextCheckAt = nextCheckAt;
        GraceDays = graceDays;
        Status = status;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public string LicenseKey { get; }
    public DateTimeOffset ActivationDate { get; }
    public DateTimeOffset NextCheckAt { get; private set; }
    public int GraceDays { get; private set; }
    public TenantSubscriptionStatus Status { get; private set; }
    public string? LastChangeReason { get; private set; }
    public Guid? LastChangedBy { get; private set; }
    public DateTimeOffset? LastChangedAt { get; private set; }

    /// <summary>
    /// Statusu dəyişir. <see cref="TenantSubscriptionStatus.KillSwitched"/>-ə birbaşa keçid
    /// bu metodla YASAQDIR — <see cref="KillSwitchOrder"/> aqreqatı vasitəsilə gedilməlidir
    /// (dörd şərtin yoxlanması üçün).
    /// </summary>
    public void SetStatus(TenantSubscriptionStatus newStatus, Guid changedBy,
        DateTimeOffset changedAt, string reason)
    {
        RequireUtc(changedAt, nameof(changedAt));
        if (newStatus == TenantSubscriptionStatus.KillSwitched)
            throw new InvalidOperationException(
                "Kill-switch birbaşa SetStatus ilə tətbiq edilmir — KillSwitchOrder aqreqatı istifadə olunmalıdır.");
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinReasonLength)
            throw new InvalidOperationException(
                $"Status dəyişikliyi səbəbi minimum {MinReasonLength} simvol olmalıdır — bu mətn vendor auditinə yazılır.");
        if (newStatus == Status) return; // idempotent

        Status = newStatus;
        LastChangeReason = cleaned;
        LastChangedBy = changedBy;
        LastChangedAt = changedAt;
        RecordEvent(new TenantSubscriptionStatusChangedEvent(
            Id, TenantId, newStatus, changedBy, cleaned, changedAt));
    }

    /// <summary>Kill-switch əmrinin nəticəsində tenant "KillSwitched"-ə keçir.</summary>
    internal void MarkKillSwitched(Guid orderedBy, DateTimeOffset orderedAt, string reason)
    {
        RequireUtc(orderedAt, nameof(orderedAt));
        Status = TenantSubscriptionStatus.KillSwitched;
        LastChangeReason = reason;
        LastChangedBy = orderedBy;
        LastChangedAt = orderedAt;
        RecordEvent(new TenantSubscriptionStatusChangedEvent(
            Id, TenantId, TenantSubscriptionStatus.KillSwitched, orderedBy, reason, orderedAt));
    }

    public void ScheduleNextCheck(DateTimeOffset when)
    {
        RequireUtc(when, nameof(when));
        NextCheckAt = when;
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

public sealed record TenantSubscriptionStatusChangedEvent(
    Guid SubscriptionId, Guid TenantId, TenantSubscriptionStatus NewStatus,
    Guid ChangedBy, string Reason, DateTimeOffset OccurredAt) : IDomainEvent;
