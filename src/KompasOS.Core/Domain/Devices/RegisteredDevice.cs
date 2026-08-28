using System;

namespace KompasOS.Core.Domain.Devices;

/// <summary>Təsdiqlənməmiş/bloklanmış cihazdan əməliyyat cəhdi.</summary>
public sealed class DeviceNotApprovedException : InvalidOperationException
{
    public DeviceNotApprovedException(string message) : base(message) { }
}

/// <summary>
/// SPEC — Bir PC-nin qeydiyyat sətri (Python <c>registered_device.py</c> 397 → kompakt köçürmə).
/// <para>
/// Vəziyyət maşını: PendingApproval → Active (Approve); Active/Pending → Blocked (Block);
/// Blocked → Active/PendingApproval (Reactivate — filial varsa Active, yoxsa geri PendingApproval);
/// </para>
/// <para>
/// <b>Aparat izi dəyişikliyi ayrı axındır (DEVICE-1):</b> müşahidə olunan iz saxlanmış izdən
/// fərqlidirsə <see cref="PendingFingerprint"/>-ə yazılır, cihaz BLOKLANMIR; admin
/// <see cref="AcceptFingerprint"/> ilə qərar verir — yalanı xəbərdarlıq əbədi qalmasın.
/// </para>
/// </summary>
public sealed class RegisteredDevice : AggregateRoot
{
    public RegisteredDevice(
        Guid id, Guid tenantId, DeviceFingerprint fingerprint,
        string shortCode, string machineName, DeviceType deviceType,
        DateTimeOffset registeredAt,
        DeviceStatus status = DeviceStatus.PendingApproval,
        Guid? storeId = null, string deviceName = "",
        Guid? approvedBy = null, DateTimeOffset? approvedAt = null,
        DateTimeOffset? lastSeenAt = null, string blockReason = "",
        DeviceFingerprint? pendingFingerprint = null)
    {
        RequireUtc(registeredAt, nameof(registeredAt));
        if (string.IsNullOrWhiteSpace(shortCode))
            throw new ArgumentException("Qısa kod boş ola bilməz — təsdiq axını ona bağlıdır.", nameof(shortCode));
        // İNVARİANT: aktiv cihazın filialı MÜTLƏQ var (DB `CHECK (status <> 'ACTIVE' OR store_id IS NOT NULL)`).
        if (status == DeviceStatus.Active && storeId is null)
            throw new InvalidOperationException("Aktiv cihaz filialsız ola bilməz.");

        Id = id;
        TenantId = tenantId;
        Fingerprint = fingerprint;
        ShortCode = shortCode;
        MachineName = machineName;
        DeviceType = deviceType;
        RegisteredAt = registeredAt;
        Status = status;
        StoreId = storeId;
        DeviceName = deviceName ?? string.Empty;
        ApprovedBy = approvedBy;
        ApprovedAt = approvedAt;
        LastSeenAt = lastSeenAt;
        BlockReason = blockReason ?? string.Empty;
        PendingFingerprint = pendingFingerprint;

        RecordEvent(new DeviceRegisteredEvent(id, tenantId, machineName, deviceType, shortCode, registeredAt));
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public DeviceFingerprint Fingerprint { get; private set; }
    public string ShortCode { get; }
    public string MachineName { get; }
    public DeviceType DeviceType { get; private set; }
    public DateTimeOffset RegisteredAt { get; }
    public DeviceStatus Status { get; private set; }
    /// <summary>Təsdiqdən əvvəl <c>null</c>. DB `ON DELETE SET NULL` ilə əlaqədardır.</summary>
    public Guid? StoreId { get; private set; }
    public string DeviceName { get; private set; }
    public Guid? ApprovedBy { get; private set; }
    public DateTimeOffset? ApprovedAt { get; private set; }
    public DateTimeOffset? LastSeenAt { get; private set; }
    public string BlockReason { get; private set; }
    /// <summary>Müşahidə olunan, lakin hələ qəbul edilməmiş aparat izi.</summary>
    public DeviceFingerprint? PendingFingerprint { get; private set; }

    public bool IsOperational => Status.AllowsOperation();

    public void RequireOperational()
    {
        if (!IsOperational)
            throw new DeviceNotApprovedException(
                $"Cihaz vəziyyəti: {Status}. Qeydiyyat kodu: {ShortCode}");
    }

    /// <summary>Lisenziya sayğacına yalnız <see cref="DeviceStatus.Active"/> düşür.
    /// Əks halda təsdiqlənməmiş cihazlar lisenziya limitini tükəndirən hücum səthinə çevrilərdi.</summary>
    public bool CountsTowardLicense() => Status == DeviceStatus.Active;

    // ─────────────────────────── APPROVE ─────────────────────────── //

    /// <summary>Cihazı təsdiqləyir və filiala təyin edir.
    /// <paramref name="approvedBy"/> = <c>null</c> avtomatik təsdiq (DEVICE_APPROVAL_REQUIRED=0).</summary>
    public void Approve(Guid storeId, string deviceName, DeviceType deviceType, Guid? approvedBy, DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        if (Status != DeviceStatus.PendingApproval)
            throw new InvalidOperationException(
                $"Yalnız təsdiq gözləyən cihaz təsdiqlənə bilər (cari: {Status}).");
        var name = (deviceName ?? string.Empty).Trim();
        if (name.Length == 0)
            throw new InvalidOperationException("Cihaz adı boş ola bilməz.");

        StoreId = storeId;
        DeviceName = name;
        DeviceType = deviceType;
        Status = DeviceStatus.Active;
        ApprovedBy = approvedBy;
        ApprovedAt = now;
        LastSeenAt = now;

        RecordEvent(new DeviceApprovedEvent(Id, TenantId, storeId, deviceType, approvedBy, now));
    }

    // ─────────────────────────── BLOCK ─────────────────────────── //

    /// <summary>Cihazı bloklayır. <paramref name="blockedBy"/> = <c>null</c> avtomatik passivləşmə.
    /// İDEMPOTENT: artıq bloklanmış cihaz üçün heç nə etmir (planlayıcı təkrar-təkrar görəcək).</summary>
    public void Block(string reason, Guid? blockedBy, DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        if (Status == DeviceStatus.Blocked) return;
        Status = DeviceStatus.Blocked;
        BlockReason = reason ?? string.Empty;
        RecordEvent(new DeviceBlockedEvent(Id, TenantId, BlockReason, blockedBy, Automatic: blockedBy is null, now));
    }

    /// <summary>Bloklanmış cihazı bərpa edir. Filialsız isə PendingApproval-a qayıdır (DEVICE-1).</summary>
    public DeviceStatus Reactivate(Guid reactivatedBy, DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        if (Status != DeviceStatus.Blocked)
            throw new InvalidOperationException(
                $"Yalnız bloklanmış cihaz bərpa edilə bilər (cari: {Status}).");
        BlockReason = string.Empty;
        LastSeenAt = now;
        if (StoreId is null)
        {
            // Heç vaxt təsdiqlənməmiş cihaz — approve axınına qayıdır. ApprovedBy TOXUNULMUR.
            Status = DeviceStatus.PendingApproval;
            return Status;
        }
        Status = DeviceStatus.Active;
        ApprovedBy = reactivatedBy;
        return Status;
    }

    /// <summary>Cihazı başqa filiala köçürür. Vəziyyət dəyişmir (təsdiqi ləğv etmir).</summary>
    public void ReassignStore(Guid storeId, DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        if (Status == DeviceStatus.PendingApproval)
            throw new InvalidOperationException(
                "Təsdiqlənməmiş cihazın filialı dəyişdirilə bilməz — `Approve` çağırın.");
        StoreId = storeId;
    }

    // ─────────────────────────── CANLILIQ ─────────────────────────── //

    public void Touch(DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        LastSeenAt = now;
    }

    /// <summary>Passivlik həddini keçibmi. LastSeenAt yoxdursa qeydiyyat anından ölçülür.</summary>
    public bool IsInactive(DateTimeOffset now, TimeSpan threshold)
    {
        RequireUtc(now, nameof(now));
        var reference = LastSeenAt ?? RegisteredAt;
        return now - reference > threshold;
    }

    // ─────────────────────────── APARAT İZİ (DEVICE-1) ─────────────────────────── //

    /// <summary>Aparat izini müqayisə edir; fərq varsa hadisə yazır, BLOKLAMIR.
    /// Hadisə yalnız iz İLK DƏYİŞDİYİNDƏ yazılır (təkrar cəhdlərdə audit dolmasın).</summary>
    /// <returns><c>true</c> uyğundur; <c>false</c> dəyişib.</returns>
    public bool VerifyFingerprint(DeviceFingerprint observed)
    {
        if (observed == Fingerprint)
        {
            // Aparat geri qaytarılıb → gözləyən dəyər artıq mövcud deyil.
            PendingFingerprint = null;
            return true;
        }
        if (PendingFingerprint == observed) return false;
        var previous = Fingerprint;
        PendingFingerprint = observed;
        RecordEvent(new DeviceFingerprintChangedEvent(
            Id, TenantId, previous, observed, DateTimeOffset.MinValue));
        return false;
    }

    /// <summary>Gözləyən izi qəbul edir və saxlanmış iz edir — uyğunsuzluq axınının bağlanma yolu.</summary>
    public DeviceFingerprint AcceptFingerprint(Guid acceptedBy, DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        if (PendingFingerprint is not DeviceFingerprint pending)
            throw new InvalidOperationException("Qəbul ediləcək yeni aparat izi yoxdur.");
        var previous = Fingerprint;
        Fingerprint = pending;
        PendingFingerprint = null;
        RecordEvent(new DeviceFingerprintAcceptedEvent(
            Id, TenantId, previous, Fingerprint, acceptedBy, now));
        return previous;
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

/// <summary>Lisenziya sayğacının anlıq vəziyyəti.</summary>
public readonly record struct DeviceLicenseUsage(int Active, int Limit);

public sealed record DeviceRegisteredEvent(
    Guid DeviceId, Guid TenantId, string MachineName, DeviceType DeviceType,
    string ShortCode, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record DeviceApprovedEvent(
    Guid DeviceId, Guid TenantId, Guid StoreId, DeviceType DeviceType,
    Guid? ApprovedBy, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record DeviceBlockedEvent(
    Guid DeviceId, Guid TenantId, string Reason, Guid? BlockedBy, bool Automatic,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record DeviceFingerprintChangedEvent(
    Guid DeviceId, Guid TenantId, DeviceFingerprint Previous, DeviceFingerprint Observed,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record DeviceFingerprintAcceptedEvent(
    Guid DeviceId, Guid TenantId, DeviceFingerprint Previous, DeviceFingerprint Accepted,
    Guid AcceptedBy, DateTimeOffset OccurredAt) : IDomainEvent;
