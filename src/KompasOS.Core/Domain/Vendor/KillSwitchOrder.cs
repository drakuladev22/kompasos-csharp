using System;

namespace KompasOS.Core.Domain.Vendor;

/// <summary>SPEC bölmə 8 — Kill-switch əmrinin ömrü.</summary>
public enum KillSwitchStatus
{
    Prepared = 0,
    Executed = 1,
    Cancelled = 2,
}

/// <summary>
/// SPEC bölmə 8 — Vendor tərəfindən verilən "tenant-ı söndür" əmri (yalnız müqavilə pozuntusu).
/// <para>
/// <b>Dörd struktur şərt (hamısı KONSTRUKTORDA yoxlanır — sonradan "unutmaq" mümkün deyil):</b>
/// (1) səbəb minimum 100 simvol (müqavilə pozuntusu qeydi — qeyri-müəyyən "böyütmək", "test" qəbul edilmir);
/// (2) <c>DataExportUrl</c> verilib (müştəri məlumatlarını götürə bilməlidir — şəffaflıq maddəsi);
/// (3) <c>EffectiveAt</c> əmrin verildiyi andan minimum 24 saat gələcəkdə (müştəriyə bildiriş pəncərəsi);
/// (4) İcra <see cref="Execute"/> ilə YALNIZ audit imzası (uzaq vendor DB-də) qeyd olunduqdan sonra
/// mümkündür — bax <see cref="AuditSealed"/> flag-ı və <see cref="MarkAuditSealed"/>.
/// </para>
/// <para>
/// <b>Niyə "Root parametri deyil":</b> müştəri Root-u kill-switch-i bloklaya bilməməlidir — Vendor tərəfli
/// müqavilə mexanizmidir. Ona görə <c>IPermissionService</c>-də flag YOXDUR; yoxlama <c>IMasterAuthGuard</c>
/// (mTLS sertifikatı) üzərindən gedir.
/// </para>
/// </summary>
public sealed class KillSwitchOrder : AggregateRoot
{
    public const int MinReasonLength = 100;
    public static readonly TimeSpan MinNoticePeriod = TimeSpan.FromHours(24);

    public KillSwitchOrder(
        Guid orderId, Guid tenantId, Guid masterActorId,
        DateTimeOffset orderedAt, DateTimeOffset effectiveAt,
        string reason, string dataExportUrl)
    {
        RequireUtc(orderedAt, nameof(orderedAt));
        RequireUtc(effectiveAt, nameof(effectiveAt));

        // Şərt 3 — bildiriş pəncərəsi.
        if (effectiveAt - orderedAt < MinNoticePeriod)
            throw new InvalidOperationException(
                $"Kill-switch əmri qüvvəyə minimum {MinNoticePeriod.TotalHours} saat sonra minə bilər — " +
                "müştəriyə bildiriş pəncərəsi (SPEC şəffaflıq maddəsi).");

        // Şərt 1 — səbəb uzunluğu.
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinReasonLength)
            throw new InvalidOperationException(
                $"Kill-switch səbəbi minimum {MinReasonLength} simvol olmalıdır — müqavilə pozuntusunun " +
                "konkret qeydi olmalıdır ('test', 'yenidən başlat' qəbul edilmir).");

        // Şərt 2 — data export URL.
        if (string.IsNullOrWhiteSpace(dataExportUrl))
            throw new InvalidOperationException(
                "Kill-switch icra edilə bilməz — müştəriyə data export URL-i verilməlidir (şəffaflıq maddəsi).");

        Id = orderId;
        TenantId = tenantId;
        MasterActorId = masterActorId;
        OrderedAt = orderedAt;
        EffectiveAt = effectiveAt;
        Reason = cleaned;
        DataExportUrl = dataExportUrl;
        Status = KillSwitchStatus.Prepared;

        RecordEvent(new KillSwitchOrderedEvent(Id, TenantId, masterActorId, effectiveAt, orderedAt));
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid MasterActorId { get; }
    public DateTimeOffset OrderedAt { get; }
    public DateTimeOffset EffectiveAt { get; }
    public string Reason { get; }
    public string DataExportUrl { get; }
    public KillSwitchStatus Status { get; private set; }

    /// <summary>Şərt 4 — uzaq vendor DB-də audit sətrinin immutable şəkildə yazıldığı andır.</summary>
    public bool AuditSealed { get; private set; }
    public DateTimeOffset? AuditSealedAt { get; private set; }
    public DateTimeOffset? ExecutedAt { get; private set; }

    /// <summary>
    /// Uzaq vendor audit_logs sətrinin yazıldığını qeyd edir. İDEMPOTENT: ilk anı saxlayır.
    /// Bundan SONRA <see cref="Execute"/> mümkündür (əvvəl DEYİL).
    /// </summary>
    public void MarkAuditSealed(DateTimeOffset sealedAt)
    {
        RequireUtc(sealedAt, nameof(sealedAt));
        if (AuditSealed) return;
        AuditSealed = true;
        AuditSealedAt = sealedAt;
    }

    /// <summary>Effective vaxtı çatdıqda tenant-ın statusunu KillSwitched-ə çevirir.</summary>
    public void Execute(TenantSubscription subscription, DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        if (subscription is null) throw new ArgumentNullException(nameof(subscription));
        if (subscription.TenantId != TenantId)
            throw new InvalidOperationException("Kill-switch əmri fərqli tenant-a aiddir.");
        if (Status != KillSwitchStatus.Prepared)
            throw new InvalidOperationException("Kill-switch əmri artıq həll edilib.");
        if (!AuditSealed)
            throw new InvalidOperationException(
                "Kill-switch icra edilə bilməz — uzaq vendor DB-də audit sətri yazılmayıb (şərt 4).");
        if (now < EffectiveAt)
            throw new InvalidOperationException("Kill-switch əmrinin qüvvəyə minmə vaxtı hələ çatmayıb.");

        subscription.MarkKillSwitched(MasterActorId, now, Reason);
        Status = KillSwitchStatus.Executed;
        ExecutedAt = now;
        RecordEvent(new KillSwitchExecutedEvent(Id, TenantId, now));
    }

    /// <summary>Master aktoru əmri icradan əvvəl geri götürür.</summary>
    public void Cancel(Guid cancelledBy, DateTimeOffset cancelledAt, string reason)
    {
        RequireUtc(cancelledAt, nameof(cancelledAt));
        if (Status != KillSwitchStatus.Prepared)
            throw new InvalidOperationException("Yalnız hazırlanmış kill-switch əmri geri götürülə bilər.");
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < TenantSubscription.MinReasonLength)
            throw new InvalidOperationException(
                $"Ləğv səbəbi minimum {TenantSubscription.MinReasonLength} simvol olmalıdır.");
        Status = KillSwitchStatus.Cancelled;
        RecordEvent(new KillSwitchCancelledEvent(Id, TenantId, cancelledBy, cleaned, cancelledAt));
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

public sealed record KillSwitchOrderedEvent(
    Guid OrderId, Guid TenantId, Guid MasterActorId,
    DateTimeOffset EffectiveAt, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record KillSwitchExecutedEvent(
    Guid OrderId, Guid TenantId, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record KillSwitchCancelledEvent(
    Guid OrderId, Guid TenantId, Guid CancelledBy, string Reason, DateTimeOffset OccurredAt) : IDomainEvent;
