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

    /// <param name="startsOn">Bayram aralığının BAŞLANĞIC günü (DAXİLDİR) — <c>null</c> =
    /// tarixsiz elan. <c>installer/migrations/002-announcement-date-range.sql</c>.</param>
    /// <param name="endsOn">Aralığın BİTMƏ günü (DAXİLDİR) — <c>null</c> = son tarixsiz.</param>
    public Announcement(
        Guid announcementId, Guid tenantId, Guid createdBy,
        string titleAz, string message, AnnouncementScope scope,
        IReadOnlyCollection<Guid> targetStoreIds,
        DateTimeOffset createdAt, DateTimeOffset updatedAt,
        bool isActive = true,
        DateTimeOffset? deactivatedAt = null, Guid? deactivatedBy = null,
        DateOnly? startsOn = null, DateOnly? endsOn = null)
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

        // chk_announcements_date_range güzgüsü (migrations/002). Yalnız BİR uc verilməsi
        // real haldır («bu tarixdən etibarən» / «bu tarixə qədər»); qadağan olunan yeganə
        // hal bitmənin başlanğıcdan ƏVVƏL olmasıdır — belə aralıq heç bir günü tutmur və
        // elan yaradıldığı andan görünməz olardı.
        if (startsOn is DateOnly s && endsOn is DateOnly e && e < s)
            throw new InvalidOperationException(
                "Elanın bitmə tarixi başlanğıc tarixindən əvvəl ola bilməz.");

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
        StartsOn = startsOn;
        EndsOn = endsOn;

        RecordEvent(new AnnouncementBroadcastEvent(
            announcementId, tenantId, createdBy, scope, targets.Count, createdAt));
    }

    /// <summary>
    /// DB sətrindən BƏRPA (hidrasiya) — <c>ShiftSwapRequest.Reconstitute</c> ilə eyni naxış.
    /// <para>
    /// <b>Yeganə fərq hadisələrdədir:</b> konstruktor <c>AnnouncementBroadcastEvent</c> yazır,
    /// bərpa isə «yeni elan yayıldı» demək DEYİL — hadisə
    /// <see cref="AggregateRoot.DiscardEvents"/> ilə atılır. Əks halda kiosk ekranını hər
    /// açanda bütün köhnə elanlar üçün bildiriş yayılardı.
    /// </para>
    /// <para>
    /// <b>Konstruktorun yoxlamaları QƏSDƏN QALIR:</b> başlıq/mətn uzunluğu və əhatə-hədəf
    /// uyğunluğu DB CHECK/trigger-lərinin güzgüsüdür — pozulmuş sətir SÜKUTLA göstərilməkdənsə
    /// açıq xəta ilə bildirilməlidir (fail-loud).
    /// </para>
    /// </summary>
    public static Announcement Reconstitute(
        Guid announcementId, Guid tenantId, Guid createdBy,
        string titleAz, string message, AnnouncementScope scope,
        IReadOnlyCollection<Guid> targetStoreIds,
        DateTimeOffset createdAt, DateTimeOffset updatedAt,
        bool isActive, DateTimeOffset? deactivatedAt, Guid? deactivatedBy,
        DateOnly? startsOn = null, DateOnly? endsOn = null)
    {
        var announcement = new Announcement(
            announcementId, tenantId, createdBy, titleAz, message, scope, targetStoreIds,
            createdAt, updatedAt, isActive, deactivatedAt, deactivatedBy, startsOn, endsOn);
        announcement.DiscardEvents();
        return announcement;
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

    /// <summary>Bayram aralığının başlanğıcı (DAXİLDİR). <c>null</c> = tarixsiz elan.</summary>
    public DateOnly? StartsOn { get; }
    /// <summary>Bayram aralığının bitməsi (DAXİLDİR). <c>null</c> = son tarixsiz.</summary>
    public DateOnly? EndsOn { get; }

    /// <summary>Elanın tarix aralığı varmı — UI-da «bayram elanı» kimi işarələmək üçün.</summary>
    public bool HasDateRange => StartsOn is not null || EndsOn is not null;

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

    /// <summary>
    /// Tarix aralığı süzgəci (migrations/002 semantikası, HƏR İKİ UC DAXİLDİR).
    /// <para>
    /// <c>NULL/NULL</c> = tarixsiz elan → HƏMİŞƏ <c>true</c>, yəni miqrasiyadan əvvəlki
    /// davranış olduğu kimi qalır. Yalnız başlanğıc = «bu tarixdən etibarən»; yalnız
    /// bitmə = «bu tarixə qədər».
    /// </para>
    /// <para>
    /// <b>Görünmə pəncərəsindən (<see cref="IsWithinVisibilityWindow"/>) AYRIDIR:</b> o,
    /// elanın YAŞINA görə avtomatik gizlətmədir (Root parametri); bu isə müəllifin
    /// qəsdən təyin etdiyi bayram aralığıdır. Hər ikisi eyni vaxtda tətbiq olunur.
    /// </para>
    /// </summary>
    public bool IsWithinDateRange(DateOnly today)
    {
        if (StartsOn is DateOnly s && today < s) return false;
        if (EndsOn is DateOnly e && today > e) return false;
        return true;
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
