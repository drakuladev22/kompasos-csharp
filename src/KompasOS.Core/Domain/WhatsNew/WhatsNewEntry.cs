using System;
using System.Collections.Generic;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Domain.WhatsNew;

/// <summary>
/// SPEC v2 Faza 8.2 — "Nə Yeni?" versiya-qeydi aqreqatı (Python <c>whats_new.py</c> köçürməsi).
/// <para>
/// <b>YAZAN ≠ OXUYAN (SPEC-in iki ayrı cümləsi):</b> "Root panelindən mətn-əlavə edilə bilən"
/// (nəşr YALNIZ Root) və "CEO/HR_Admin görünüşündə" (oxu — rəhbərlik VƏ digər hədəf rollar).
/// Bu, <see cref="TargetRoles"/> ilə həll olunur: boş dəst = HAMI görür, doldurulmuş dəst =
/// yalnız o rollar (use-case səviyyəsində "yalnız Root nəşr edə bilər" tətbiq olunur, çünki
/// bu, aktor-hədəf İYERARXİYASI DEYİL — sadəcə YAZMA səlahiyyətinin özüdür).
/// </para>
/// <para>
/// <b><see cref="Dismiss"/> ENTRY-nin ÖZ vəziyyətinə TƏSİR ETMİR:</b> rədd FƏRDİDİR
/// (<c>whats_new_dismissals</c> sətri) — bir işçinin rəddi digərinin hələ görməsinə mane
/// olmamalıdır. Metod entry üzərindən çağırılır (aqreqat KÖK-dür), lakin yalnız entry-nin
/// AKTİV olduğunu yoxlayır və hadisə yayır; sətri yazmaq use-case-in repository çağırışıdır.
/// </para>
/// </summary>
public sealed class WhatsNewEntry : AggregateRoot
{
    /// <summary>Başlıq zolağının ölçüsündən qaynaqlanan sərhəd — Root parametri DEYİL
    /// (Python modulunun eyni qeydi: "EKRANIN ölçüsünün nəticəsidir").</summary>
    public const int MaxVersionLabelLength = 40;
    public const int MinTitleLength = 3;
    public const int MinBodyLength = 10;

    public WhatsNewEntry(
        Guid entryId, Guid tenantId, Guid publishedBy,
        string versionLabel, string titleAz, string bodyAz,
        IReadOnlyCollection<SystemRole> targetRoles,
        DateTimeOffset publishedAt,
        bool isActive = true)
    {
        RequireUtc(publishedAt, nameof(publishedAt));

        var label = (versionLabel ?? string.Empty).Trim();
        if (label.Length == 0 || label.Length > MaxVersionLabelLength)
            throw new InvalidOperationException(
                $"Versiya etiketi 1-{MaxVersionLabelLength} simvol olmalıdır (məs. «0.2.0 (avqust)»).");
        var title = (titleAz ?? string.Empty).Trim();
        if (title.Length < MinTitleLength)
            throw new InvalidOperationException($"Başlıq minimum {MinTitleLength} simvol olmalıdır.");
        var body = (bodyAz ?? string.Empty).Trim();
        if (body.Length < MinBodyLength)
            throw new InvalidOperationException($"Mətn minimum {MinBodyLength} simvol olmalıdır.");

        Id = entryId;
        TenantId = tenantId;
        PublishedBy = publishedBy;
        VersionLabel = label;
        TitleAz = title;
        BodyAz = body;
        TargetRoles = new HashSet<SystemRole>(targetRoles ?? Array.Empty<SystemRole>());
        PublishedAt = publishedAt;
        IsActive = isActive;

        RecordEvent(new WhatsNewPublishedEvent(entryId, tenantId, publishedBy, label, publishedAt));
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid PublishedBy { get; }
    public string VersionLabel { get; }
    public string TitleAz { get; }
    public string BodyAz { get; }

    /// <summary>Boş dəst = HAMI görür. Doldurulmuşsa yalnız bu rollar (<see cref="VisibleTo"/>).</summary>
    public IReadOnlySet<SystemRole> TargetRoles { get; }
    public DateTimeOffset PublishedAt { get; }
    public bool IsActive { get; private set; }

    public bool VisibleTo(SystemRole role) => TargetRoles.Count == 0 || TargetRoles.Contains(role);

    /// <summary>Root qeydi arxivləşdirir — sətir SİLİNMİR, yeni oxucular artıq görmür.</summary>
    public void Deactivate()
    {
        if (!IsActive)
            throw new InvalidOperationException("Bu versiya qeydi artıq arxivləşdirilib.");
        IsActive = false;
    }

    /// <summary>
    /// Bir işçi bu qeydi rədd edir (görməməzlikdən gəlir) — FƏRDİ əməliyyatdır, entry-nin
    /// ÖZÜNÜ dəyişdirmir (bax siniif başlığı). Yalnız aktiv qeyd rədd edilə bilər —
    /// arxivləşmiş qeyd artıq heç kimə göstərilmədiyi üçün "rədd" mənasızdır.
    /// </summary>
    public void Dismiss(Guid employeeId, DateTimeOffset dismissedAt)
    {
        RequireUtc(dismissedAt, nameof(dismissedAt));
        if (!IsActive)
            throw new InvalidOperationException("Arxivləşmiş versiya qeydi rədd edilə bilməz.");
        RecordEvent(new WhatsNewDismissedEvent(Id, TenantId, employeeId, dismissedAt));
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

public sealed record WhatsNewPublishedEvent(
    Guid EntryId, Guid TenantId, Guid PublishedBy, string VersionLabel,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record WhatsNewDismissedEvent(
    Guid EntryId, Guid TenantId, Guid EmployeeId, DateTimeOffset OccurredAt) : IDomainEvent;
