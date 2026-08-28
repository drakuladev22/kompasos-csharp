using System;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.Announcements;

/// <summary>SPEC Faza 8 — <c>announcements.scope</c> DB CHECK ilə eyni iki dəyər.</summary>
public enum AnnouncementScope
{
    /// <summary>Bütün mağazalar — mağazası olmayan işçi də görür.</summary>
    All = 0,
    /// <summary>Yalnız konkret mağaza siyahısı.</summary>
    StoreList = 1,
}

/// <summary>
/// SPEC Faza 8 — Elan aqreqatı (broadcast). Python <c>announcement.py</c> köçürməsi.
/// <para>
/// <b>BİR-TƏRƏFLİDİR:</b> bir müəllif, çox oxucu, CAVAB YOXDUR. Reply/thread/reaction
/// sahəsi YOXDUR və əlavə edilmir — spesifikasiyanın açıq tələbi (dəstək çat-dən fərq).
/// </para>
/// <para>
/// <b>Fiziki DELETE YOXDUR:</b> geri çəkmə (<see cref="Withdraw"/>) yalnız yeni görüntülənməni
/// dayandırır, tarixi sətri yox. İşçilər elanı artıq görmüş ola bilər.
/// </para>
/// <para>
/// <b>Əhatə ziddiyyəti burada yoxlanılır:</b> DB trigger-i yalnız YARIM qaydanı tutur
/// (ALL-a hədəf əlavə edilməsin); STORE_LIST-in ən azı bir hədəfi olmalıdır tələbi
/// DEFERRABLE trigger ilə tətbiq oluna bilmədiyi üçün konstruktorda tətbiq olunur.
/// </para>
/// </summary>
public sealed class Announcement : AggregateRoot
{
    /// <summary><c>announcements.title_az</c> DB CHECK-i (migrations/020: &gt;= 3).</summary>
    public const int MinTitleLength = 3;
    /// <summary><c>announcements.message</c> DB CHECK-i (migrations/020: &gt;= 5).</summary>
    public const int MinMessageLength = 5;

    public Announcement(
        Guid announcementId, Guid tenantId, Guid createdBy,
        string titleAz, string message, AnnouncementScope scope,
        IReadOnlyCollection<Guid> targetStoreIds,
        DateTimeOffset createdAt, DateTimeOffset updatedAt,
        bool isActive = true,
        DateTimeOffset? deactivatedAt = null, Guid? deactivatedBy = null)
    {
        RequireUtc(createdAt, nameof(createdAt));
        RequireUtc(updatedAt, nameof(updatedAt));

        var cleanedTitle = (titleAz ?? string.Empty).Trim();
        if (cleanedTitle.Length < MinTitleLength)
            throw new InvalidOperationException(
                $"Elan başlığı minimum {MinTitleLength} simvol olmalıdır.");
        var cleanedMessage = (message ?? string.Empty).Trim();
        if (cleanedMessage.Length < MinMessageLength)
            throw new InvalidOperationException(
                $"Elan mətni minimum {MinMessageLength} simvol olmalıdır.");

        var targets = new HashSet<Guid>(targetStoreIds ?? Array.Empty<Guid>());
        // Əhatə ziddiyyəti — həm bu, həm əks tərəfi:
        if (scope == AnnouncementScope.StoreList && targets.Count == 0)
            throw new InvalidOperationException(
                "STORE_LIST əhatəsi ən azı bir mağaza tələb edir.");
        if (scope == AnnouncementScope.All && targets.Count > 0)
            throw new InvalidOperationException(
                "ALL əhatəsinə mağaza hədəfi əlavə edilə bilməz.");

        // chk_announcement_deactivation güzgüsü (migrations/020).
        if (!isActive && (deactivatedAt is null || deactivatedBy is null))
            throw new InvalidOperationException(
                "Geri çəkilmiş elan geri çəkilmə anını və şəxsini tələb edir.");
        if (deactivatedAt is DateTimeOffset dat) RequireUtc(dat, nameof(deactivatedAt));

        Id = announcementId;
        TenantId = tenantId;
        CreatedBy = createdBy;
        TitleAz = cleanedTitle;
        Message = cleanedMessage;
        Scope = scope;
        TargetStoreIds = targets;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
        IsActive = isActive;
        DeactivatedAt = deactivatedAt;
        DeactivatedBy = deactivatedBy;

        RecordEvent(new AnnouncementBroadcastEvent(
            announcementId, tenantId, createdBy, scope, targets.Count, createdAt));
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid CreatedBy { get; }
    public string TitleAz { get; }
    public string Message { get; }
    public AnnouncementScope Scope { get; }
    public IReadOnlySet<Guid> TargetStoreIds { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public bool IsActive { get; private set; }
    public DateTimeOffset? DeactivatedAt { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    /// <summary>Store-scoping: ALL həmişə görünür; STORE_LIST yalnız hədəfə uyğunsa.
    /// <c>storeId=null</c> (mərkəz ofis): STORE_LIST gizlənir, ALL yenə görünür.</summary>
    public bool VisibleToStore(Guid? storeId)
    {
        if (Scope == AnnouncementScope.All) return true;
        return storeId is Guid id && TargetStoreIds.Contains(id);
    }

    /// <summary>ROOT parametri ANNOUNCEMENT_VISIBILITY_DAYS — köhnə elan avtomatik gizlənir.
    /// <c>visibilityDays &lt;= 0</c> → sərhədsiz görüntülənmə (Root sıfırlasa belə sistem çökməsin).</summary>
    public bool IsWithinVisibilityWindow(DateTimeOffset now, int visibilityDays)
    {
        RequireUtc(now, nameof(now));
        if (visibilityDays <= 0) return true;
        return CreatedAt.AddDays(visibilityDays) > now;
    }

    /// <summary>Admin elanı geri çəkir — sətir SİLİNMİR (soft delete).</summary>
    public void Withdraw(Guid deactivatedBy, DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        if (!IsActive)
            throw new InvalidOperationException("Bu elan artıq geri çəkilib.");
        IsActive = false;
        DeactivatedAt = now;
        DeactivatedBy = deactivatedBy;
        UpdatedAt = now;
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

public sealed record AnnouncementBroadcastEvent(
    Guid AnnouncementId, Guid TenantId, Guid CreatedBy,
    AnnouncementScope Scope, int StoreCount, DateTimeOffset OccurredAt) : IDomainEvent;
