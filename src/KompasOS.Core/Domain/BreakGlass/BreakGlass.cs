using System;

namespace KompasOS.Core.Domain.BreakGlass;

/// <summary>SPEC v2 Faza 5.4 — <c>break_glass_grants.status</c> DB CHECK ilə eyni.</summary>
public enum BreakGlassStatus
{
    PendingApproval = 0,
    Active = 1,
    Expired = 2,
    Rejected = 3,
    Revoked = 4,
}

public static class BreakGlassStatusExtensions
{
    /// <summary><see cref="BreakGlassStatus.Active"/> TERMİNAL DEYİL —
    /// ya vaxtı çatıb Expired, ya da Root Revoke edəcək.</summary>
    public static bool IsTerminal(this BreakGlassStatus s) =>
        s is BreakGlassStatus.Expired or BreakGlassStatus.Rejected or BreakGlassStatus.Revoked;
}

/// <summary>
/// SPEC v2 Faza 5.4 — Reyestr sətri: «bu işçi böhran anında fövqəladə səlahiyyət istəyə bilər».
/// <para>
/// Aqreqat DEYİL — sadə dəyər daşıyıcısı; hadisə yaymır (audit trail birbaşa yazır).
/// Root özünü təyin edə bilməz (mexanizmin bütün mənası Root-un ƏLÇATMAZ olması ilə bağlıdır).
/// </para>
/// </summary>
public sealed class BreakGlassTrustee
{
    public BreakGlassTrustee(
        Guid trusteeId, Guid tenantId, Guid employeeId, Guid designatedBy,
        DateTimeOffset designatedAt, bool isActive = true,
        Guid? revokedBy = null, DateTimeOffset? revokedAt = null)
    {
        RequireUtc(designatedAt, nameof(designatedAt));
        if (employeeId == designatedBy)
            throw new InvalidOperationException(
                "Root özünü ehtiyat-admin təyin edə bilməz.");
        if (revokedAt is DateTimeOffset rat) RequireUtc(rat, nameof(revokedAt));
        // chk_trustee_revocation güzgüsü.
        if (isActive != (revokedAt is null))
            throw new InvalidOperationException(
                "Ehtiyat-admin sətrinin ləğv vəziyyəti ziddiyyətlidir.");

        Id = trusteeId;
        TenantId = tenantId;
        EmployeeId = employeeId;
        DesignatedBy = designatedBy;
        DesignatedAt = designatedAt;
        IsActive = isActive;
        RevokedBy = revokedBy;
        RevokedAt = revokedAt;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid EmployeeId { get; }
    public Guid DesignatedBy { get; }
    public DateTimeOffset DesignatedAt { get; }
    public bool IsActive { get; private set; }
    public Guid? RevokedBy { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>Təyinatı ləğv edir — sətir SİLİNMİR (soft delete).</summary>
    public void Revoke(Guid revokedBy, DateTimeOffset revokedAt)
    {
        RequireUtc(revokedAt, nameof(revokedAt));
        if (!IsActive)
            throw new InvalidOperationException("Ehtiyat-admin təyinatı artıq ləğv edilib.");
        IsActive = false;
        RevokedBy = revokedBy;
        RevokedAt = revokedAt;
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

/// <summary>
/// SPEC v2 Faza 5.4 — Fövqəladə səlahiyyətin BİR istifadəsi.
/// <para>
/// Vəziyyət maşını:
/// PendingApproval → (approve) → Active → (vaxt) → Expired
///                 → (reject) → Rejected
///                 → (təsdiq pəncərəsi keçdi) → Expired
/// Active → (revoke) → Revoked
/// </para>
/// <para>
/// <b>Rədd və Expired iki fərqli statusdur:</b> rədd İNSAN qərarıdır, cavabsız qalmış sorğu heç
/// kimin qərarı deyil — «kim rədd etdi?» sualı yalan cavabla dolmasın deyə ayrı statuslar.
/// </para>
/// <para>
/// <b>Vaxt-məhduddur, uzadıla bilmir:</b> uzatma metodu olsaydı «müvəqqəti» səlahiyyət daimi
/// səlahiyyətə çevrilərdi. Lazım olarsa YENİ sorğu — aylıq tavana düşür.
/// </para>
/// </summary>
public sealed class BreakGlassGrant : AggregateRoot
{
    /// <summary><c>break_glass_grants.reason</c> DB CHECK: &gt;= 10 (test/kod sözü qəbul edilməsin).</summary>
    public const int MinReasonLength = 10;
    public const int MinDecisionReasonLength = 10;

    public BreakGlassGrant(
        Guid grantId, Guid tenantId, Guid requestedBy, string reason,
        DateTimeOffset requestedAt, DateTimeOffset approvalExpiresAt)
    {
        RequireUtc(requestedAt, nameof(requestedAt));
        RequireUtc(approvalExpiresAt, nameof(approvalExpiresAt));
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinReasonLength)
            throw new InvalidOperationException(
                $"Fövqəladə giriş səbəbi minimum {MinReasonLength} simvol olmalıdır — " +
                "bu mətn audit jurnalına düşür və vendor bazasına göndərilir.");

        Id = grantId;
        TenantId = tenantId;
        RequestedBy = requestedBy;
        Reason = cleaned;
        RequestedAt = requestedAt;
        ApprovalExpiresAt = approvalExpiresAt;
        Status = BreakGlassStatus.PendingApproval;

        RecordEvent(new BreakGlassRequestedEvent(
            grantId, tenantId, requestedBy, cleaned, approvalExpiresAt, requestedAt));
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid RequestedBy { get; }
    public string Reason { get; private set; }
    public DateTimeOffset RequestedAt { get; }
    public DateTimeOffset ApprovalExpiresAt { get; }

    public BreakGlassStatus Status { get; private set; }
    public Guid? ApprovedBy { get; private set; }
    public DateTimeOffset? ApprovedAt { get; private set; }
    public DateTimeOffset? ExpiresAt { get; private set; }
    public Guid? RevokedBy { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public DateTimeOffset? VendorSyncedAt { get; private set; }

    public bool IsPending => Status == BreakGlassStatus.PendingApproval;

    /// <summary>
    /// DB sətrindən aqreqatı BƏRPA edir.
    ///
    /// <para>
    /// <b>Konstruktordan FƏRQİ:</b> konstruktor YENİ sorğu yaradır — statusu həmişə
    /// <see cref="BreakGlassStatus.PendingApproval"/> qoyur və
    /// <see cref="BreakGlassRequestedEvent"/> qeyd edir. Bərpa isə keçmişdə baş vermiş
    /// hadisəni oxuyur: status/təsdiq/ləğv sahələri DB-dəki kimi qurulur və
    /// <b>heç bir hadisə qeyd edilmir</b> — əks halda tətbiq hər açılışda köhnə
    /// sorğuları «yeni fövqəladə giriş» kimi vendor bazasına göndərərdi.
    /// </para>
    ///
    /// <para>
    /// <b>Səbəb uzunluğu burada yoxlanılmır:</b> sətir artıq DB-dədir və orada
    /// <c>CHECK (char_length(trim(reason)) >= 10)</c> onsuz da tətbiq olunub. Bərpada
    /// təkrar yoxlamaq köhnə (miqrasiyadan əvvəlki) sətri OXUNMAZ edərdi —
    /// <see cref="Fine.Reconstitute"/> ilə eyni prinsip.
    /// </para>
    /// </summary>
    public static BreakGlassGrant Reconstitute(
        Guid grantId, Guid tenantId, Guid requestedBy, string reason,
        DateTimeOffset requestedAt, DateTimeOffset approvalExpiresAt,
        BreakGlassStatus status, Guid? approvedBy, DateTimeOffset? approvedAt,
        DateTimeOffset? expiresAt, Guid? revokedBy, DateTimeOffset? revokedAt,
        DateTimeOffset? vendorSyncedAt)
    {
        // Konstruktorun səbəb yoxlamasını yan keçmək üçün boşluqla doldurulmuş
        // yer tutucu ötürülür, sonra həqiqi dəyər təyin edilir.
        var grant = new BreakGlassGrant(
            grantId, tenantId, requestedBy,
            reason is { Length: >= MinReasonLength } ? reason : new string('·', MinReasonLength),
            requestedAt, approvalExpiresAt)
        {
            Status = status,
            ApprovedBy = approvedBy,
            ApprovedAt = approvedAt,
            ExpiresAt = expiresAt,
            RevokedBy = revokedBy,
            RevokedAt = revokedAt,
            VendorSyncedAt = vendorSyncedAt,
        };
        if (reason is not null) grant.Reason = reason.Trim();

        // Konstruktorun yaydığı «yeni sorğu» hadisəsi atılır — bu, bərpadır, yeni hadisə deyil.
        grant.CollectEvents();
        return grant;
    }

    /// <summary>Səlahiyyət BU ANDA qüvvədədirmi. Status təkbaşına kifayət etmir —
    /// vaxt yoxlaması hər çağırışda burada olur ki, planlayıcı gecikəndə də səlahiyyət verilməsin.</summary>
    public bool IsEffectiveAt(DateTimeOffset moment)
    {
        RequireUtc(moment, nameof(moment));
        if (Status != BreakGlassStatus.Active) return false;
        if (ExpiresAt is null) return false;
        return moment < ExpiresAt.Value;
    }

    /// <summary>İkinci-etibarlı şəxs təsdiqləyir — səlahiyyət BU ANDAN başlayır.</summary>
    public void Approve(Guid approverId, DateTimeOffset approvedAt, int durationMinutes)
    {
        RequireUtc(approvedAt, nameof(approvedAt));
        RequirePending();
        if (approverId == RequestedBy)
            throw new InvalidOperationException(
                "Fövqəladə girişi sorğu verən şəxs özü təsdiqləyə bilməz.");
        if (approvedAt > ApprovalExpiresAt)
            throw new InvalidOperationException("Təsdiq pəncərəsi bağlanıb.");
        if (durationMinutes <= 0)
            throw new ArgumentOutOfRangeException(nameof(durationMinutes),
                "Fövqəladə səlahiyyət müddəti müsbət olmalıdır.");

        Status = BreakGlassStatus.Active;
        ApprovedBy = approverId;
        ApprovedAt = approvedAt;
        ExpiresAt = approvedAt.AddMinutes(durationMinutes);
        RecordDecision(approverId, approved: true, reason: null);
    }

    /// <summary>İkinci-etibarlı şəxs RƏDD edir — sətir qalır, səbəb yazılır.</summary>
    public void Reject(Guid approverId, DateTimeOffset decidedAt, string reason)
    {
        RequireUtc(decidedAt, nameof(decidedAt));
        RequirePending();
        if (approverId == RequestedBy)
            throw new InvalidOperationException(
                "Fövqəladə girişi sorğu verən şəxs özü rədd edə bilməz.");
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinDecisionReasonLength)
            throw new InvalidOperationException(
                $"Rədd səbəbi minimum {MinDecisionReasonLength} simvol olmalıdır.");

        Status = BreakGlassStatus.Rejected;
        ApprovedBy = approverId;
        RecordDecision(approverId, approved: false, reason: cleaned);
    }

    /// <summary>Təsdiq pəncərəsi keçmiş sorğunu bağlayır (planlayıcı).</summary>
    public bool ExpireIfUnapproved(DateTimeOffset moment)
    {
        RequireUtc(moment, nameof(moment));
        if (!IsPending || moment <= ApprovalExpiresAt) return false;
        Status = BreakGlassStatus.Expired;
        return true;
    }

    /// <summary>Vaxtı çatmış AKTİV səlahiyyəti bağlayır (planlayıcı).</summary>
    public bool ExpireIfElapsed(DateTimeOffset moment)
    {
        RequireUtc(moment, nameof(moment));
        if (Status != BreakGlassStatus.Active) return false;
        if (ExpiresAt is null || moment < ExpiresAt.Value) return false;
        Status = BreakGlassStatus.Expired;
        return true;
    }

    /// <summary>Root qayıdıb aktiv səlahiyyəti VAXTINDAN ƏVVƏL dayandırır.</summary>
    public void Revoke(Guid revokedBy, DateTimeOffset revokedAt, string reason)
    {
        RequireUtc(revokedAt, nameof(revokedAt));
        if (Status != BreakGlassStatus.Active)
            throw new InvalidOperationException(
                "Yalnız aktiv fövqəladə səlahiyyət dayandırıla bilər.");
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinDecisionReasonLength)
            throw new InvalidOperationException(
                $"Dayandırma səbəbi minimum {MinDecisionReasonLength} simvol olmalıdır.");
        Status = BreakGlassStatus.Revoked;
        RevokedBy = revokedBy;
        RevokedAt = revokedAt;
        RecordDecision(revokedBy, approved: false, reason: cleaned);
    }

    /// <summary>Vendor bazasına yazıldı. İDEMPOTENT: ilk anı saxlayır.</summary>
    public void MarkVendorSynced(DateTimeOffset syncedAt)
    {
        RequireUtc(syncedAt, nameof(syncedAt));
        VendorSyncedAt ??= syncedAt;
    }

    private void RequirePending()
    {
        if (!IsPending)
            throw new InvalidOperationException(
                "Fövqəladə giriş sorğusu artıq qərara bağlanıb.");
    }

    private void RecordDecision(Guid approverId, bool approved, string? reason)
    {
        RecordEvent(new BreakGlassDecidedEvent(
            Id, TenantId, approverId, approved, reason, ExpiresAt,
            OccurredAt: DateTimeOffset.MinValue));   // OccurredAt use case tərəfindən Clock ilə doldurulur — burada ilkin dəyər
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

public sealed record BreakGlassRequestedEvent(
    Guid GrantId, Guid TenantId, Guid RequestedBy, string Reason,
    DateTimeOffset ApprovalExpiresAt, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record BreakGlassDecidedEvent(
    Guid GrantId, Guid TenantId, Guid ApproverId, bool Approved,
    string? Reason, DateTimeOffset? ExpiresAt, DateTimeOffset OccurredAt) : IDomainEvent;
