using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace KompasOS.Core.Domain.FieldReports;

/// <summary>SPEC — <c>field_reports.status</c>. DELETED yoxdur və olmayacaq (migrations/037 REVOKE DELETE).</summary>
public enum FieldReportStatus
{
    Submitted = 0,
    InProgress = 1,
    Resolved = 2,
    Dismissed = 3,
}

public static class FieldReportStatusExtensions
{
    public static bool IsOpen(this FieldReportStatus s) =>
        s is FieldReportStatus.Submitted or FieldReportStatus.InProgress;
    public static bool IsTerminal(this FieldReportStatus s) => !s.IsOpen();
}

/// <summary>
/// SPEC Faza 3 — Auditin bir checklist bəndi. Aqreqat DEYİL — valideyn hesabatla birlikdə yaşayır.
/// </summary>
public sealed class FieldReportChecklistItem
{
    public const int MinItemTextLength = 3;

    public FieldReportChecklistItem(
        Guid itemId, Guid tenantId, Guid reportId,
        int positionNo, string itemText,
        DateTimeOffset createdAt, DateTimeOffset updatedAt,
        bool? passed = null, bool isBlocking = false,
        bool photoRequired = false, string? photoRef = null, string? note = null)
    {
        RequireUtc(createdAt, nameof(createdAt));
        RequireUtc(updatedAt, nameof(updatedAt));
        var cleaned = (itemText ?? string.Empty).Trim();
        if (cleaned.Length < MinItemTextLength)
            throw new InvalidOperationException(
                $"Checklist bəndinin mətni minimum {MinItemTextLength} simvol olmalıdır.");
        if (positionNo < 1)
            throw new InvalidOperationException(
                "Checklist bəndinin sırası 1-dən kiçik ola bilməz.");

        Id = itemId;
        TenantId = tenantId;
        ReportId = reportId;
        PositionNo = positionNo;
        ItemText = cleaned;
        IsBlocking = isBlocking;
        PhotoRequired = photoRequired;
        PhotoRef = CleanOptional(photoRef);
        Note = CleanOptional(note);
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;

        // Cavab ƏN SONDA verilir ki, foto qaydası artıq qurulmuş PhotoRef üstündə işləsin.
        Passed = null;
        if (passed is bool p) ApplyAnswer(p);
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid ReportId { get; }
    public int PositionNo { get; }
    public string ItemText { get; }
    public bool IsBlocking { get; }
    public bool PhotoRequired { get; }
    public string? PhotoRef { get; private set; }
    public string? Note { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public bool? Passed { get; private set; }

    public bool IsAnswered => Passed.HasValue;

    /// <summary>Bu bənd düzəliş tapşırığı doğururmu. <c>Passed==false</c> — cavabsız SAYILMIR.</summary>
    public bool IsBlockingFailure => Passed == false && IsBlocking;

    public void Answer(bool passed, DateTimeOffset now, string? note = null, string? photoRef = null)
    {
        RequireUtc(now, nameof(now));
        if (photoRef is not null) PhotoRef = CleanOptional(photoRef);
        if (note is not null) Note = CleanOptional(note);
        ApplyAnswer(passed);
        UpdatedAt = now;
    }

    public void AttachPhoto(string photoRef, DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        var cleaned = CleanOptional(photoRef)
            ?? throw new InvalidOperationException("Foto istinadı boş ola bilməz.");
        PhotoRef = cleaned;
        UpdatedAt = now;
    }

    private void ApplyAnswer(bool passed)
    {
        // Foto qaydası: bənd cavablanan anda tələb olunur (sətrin YARANMASI anında yox).
        if (PhotoRequired && PhotoRef is null)
            throw new InvalidOperationException(
                $"«{ItemText}» bəndi üçün foto-sübut məcburidir — şəkil əlavə edin.");
        Passed = passed;
    }

    internal static string? CleanOptional(string? value)
    {
        if (value is null) return null;
        var t = value.Trim();
        return t.Length == 0 ? null : t;
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

/// <summary>
/// SPEC Faza 3 — Sahə hesabatı aqreqatı (Python <c>field_report.py</c> köçürməsi).
/// <para>
/// <b>BİR aqreqat, İKİ şablon:</b> Mağaza auditi və insident bildirişi EYNİ axındır —
/// şablon fərqi <c>report_type</c> sütununda yaşayır (kataloqdan oxunur). Kod içində
/// <c>if report_type == "STORE_AUDIT"</c> nə var, nə də olmalıdır.
/// </para>
/// <para>
/// <b>photo_required domendə məcbur edilir, DB-də yox:</b> yükləmə asinxrondur (SQLite spool
/// → Drive). Foto bəndin CAVABLANMASI anında tələb olunur, sətrin YARANMASI anında yox.
/// </para>
/// </summary>
public sealed class FieldReport : AggregateRoot
{
    /// <summary>DB CHECK: <c>char_length(trim(detail)) &gt;= 5</c> — döşəmə, siyasət deyil.</summary>
    public const int SchemaMinDetailLength = 5;
    /// <summary>Fallback — həqiqi mənbə <c>system_limits.FIELD_REPORT_MAX_PHOTOS</c>.</summary>
    public const int FallbackMaxPhotos = 10;

    public FieldReport(
        Guid reportId, Guid tenantId, string reportType, string category,
        Guid storeId, Guid reportedBy, string detail,
        DateTimeOffset createdAt, DateTimeOffset updatedAt,
        IEnumerable<string>? photoRefs = null,
        FieldReportStatus status = FieldReportStatus.Submitted,
        IEnumerable<FieldReportChecklistItem>? items = null,
        Guid? resolvedBy = null, DateTimeOffset? resolvedAt = null,
        string? resolutionNote = null,
        int minDetailLength = SchemaMinDetailLength)
    {
        RequireUtc(createdAt, nameof(createdAt));
        RequireUtc(updatedAt, nameof(updatedAt));
        var cleanedType = (reportType ?? string.Empty).Trim().ToUpperInvariant();
        var cleanedCategory = (category ?? string.Empty).Trim().ToUpperInvariant();
        var cleanedDetail = (detail ?? string.Empty).Trim();
        if (cleanedType.Length == 0 || cleanedCategory.Length == 0)
            throw new InvalidOperationException(
                "Hesabatın şablonu və kateqoriyası boş ola bilməz.");
        // Döşəmə həmişə tətbiq olunur (Root 0 yazsa belə sxem CHECK-i sətri rədd edərdi).
        var threshold = Math.Max(SchemaMinDetailLength, minDetailLength);
        if (cleanedDetail.Length < threshold)
            throw new InvalidOperationException(
                $"Hesabatın təsviri minimum {threshold} simvol olmalıdır.");
        // chk_field_report_resolution güzgüsü.
        if (status.IsTerminal() && (resolvedBy is null || resolvedAt is null))
            throw new InvalidOperationException(
                "Bağlanmış hesabat qərar sahibini və anını tələb edir.");
        if (resolvedAt is DateTimeOffset rat) RequireUtc(rat, nameof(resolvedAt));

        Id = reportId;
        TenantId = tenantId;
        ReportType = cleanedType;
        Category = cleanedCategory;
        StoreId = storeId;
        ReportedBy = reportedBy;
        Detail = cleanedDetail;
        _photoRefs = new List<string>(DedupeRefs(photoRefs ?? Array.Empty<string>()));
        Status = status;
        Items = new ReadOnlyCollection<FieldReportChecklistItem>(
            new List<FieldReportChecklistItem>(items ?? Array.Empty<FieldReportChecklistItem>()));
        ResolvedBy = resolvedBy;
        ResolvedAt = resolvedAt;
        ResolutionNote = FieldReportChecklistItem.CleanOptional(resolutionNote);
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;

        RecordEvent(new FieldReportSubmittedEvent(
            reportId, tenantId, cleanedType, cleanedCategory, storeId, reportedBy,
            BlockingFailures.Count, createdAt));
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public string ReportType { get; }
    public string Category { get; }
    public Guid StoreId { get; }
    public Guid ReportedBy { get; }
    public string Detail { get; }

    private readonly List<string> _photoRefs;
    public IReadOnlyList<string> PhotoRefs => new ReadOnlyCollection<string>(_photoRefs);
    public FieldReportStatus Status { get; private set; }
    public IReadOnlyList<FieldReportChecklistItem> Items { get; }
    public Guid? ResolvedBy { get; private set; }
    public DateTimeOffset? ResolvedAt { get; private set; }
    public string? ResolutionNote { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyList<FieldReportChecklistItem> BlockingFailures =>
        Items.Where(i => i.IsBlockingFailure).ToArray();
    public int AnsweredCount => Items.Count(i => i.IsAnswered);
    public int PassedCount => Items.Count(i => i.Passed == true);

    /// <summary>Cavablanmış bəndlərin neçə faizi keçib. <c>null</c> = heç bir bənd cavablanmayıb
    /// (SIFIR QAYTARMIR — «0% keçdi» ilə «hələ heç nə yoxlanılmayıb» fərqli hallardır).</summary>
    public double? AuditScore
    {
        get
        {
            var answered = AnsweredCount;
            if (answered == 0) return null;
            return 100.0 * PassedCount / answered;
        }
    }

    /// <summary>Foto əlavə edir. Təkrar sükutla atılır (növbə tərəfindən yenidən təsdiq mümkündür).</summary>
    public void AddPhoto(string photoRef, DateTimeOffset now, int maxPhotos = FallbackMaxPhotos)
    {
        RequireUtc(now, nameof(now));
        var cleaned = FieldReportChecklistItem.CleanOptional(photoRef)
            ?? throw new InvalidOperationException("Foto istinadı boş ola bilməz.");
        if (_photoRefs.Contains(cleaned)) return;   // idempotent
        var ceiling = Math.Max(1, maxPhotos);
        if (_photoRefs.Count >= ceiling)
            throw new InvalidOperationException(
                $"Bir hesabata maksimum {ceiling} şəkil əlavə edilə bilər.");
        _photoRefs.Add(cleaned);
        UpdatedAt = now;
    }

    public void StartProgress(DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        if (Status != FieldReportStatus.Submitted)
            throw new InvalidOperationException(
                "Yalnız təzə təqdim edilmiş hesabat icraya götürülə bilər.");
        Status = FieldReportStatus.InProgress;
        UpdatedAt = now;
    }

    /// <summary>Resolved və ya Dismissed. Qeyd MƏCBURİDİR.</summary>
    public void Close(FieldReportStatus status, Guid closedBy, string note, DateTimeOffset now,
        int minNoteLength = SchemaMinDetailLength)
    {
        RequireUtc(now, nameof(now));
        if (status.IsOpen())
            throw new InvalidOperationException(
                "Bağlanma yalnız RESOLVED və ya DISMISSED ola bilər.");
        if (Status.IsTerminal())
            throw new InvalidOperationException("Bağlanmış hesabat yenidən bağlana bilməz.");
        var cleaned = (note ?? string.Empty).Trim();
        var threshold = Math.Max(SchemaMinDetailLength, minNoteLength);
        if (cleaned.Length < threshold)
            throw new InvalidOperationException(
                $"Bağlanma qeydi minimum {threshold} simvol olmalıdır.");

        Status = status;
        ResolvedBy = closedBy;
        ResolvedAt = now;
        ResolutionNote = cleaned;
        UpdatedAt = now;
    }

    private static IEnumerable<string> DedupeRefs(IEnumerable<string> refs)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in refs)
        {
            var cleaned = FieldReportChecklistItem.CleanOptional(r);
            if (cleaned is not null && seen.Add(cleaned)) yield return cleaned;
        }
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

public sealed record FieldReportSubmittedEvent(
    Guid ReportId, Guid TenantId, string ReportType, string Category,
    Guid StoreId, Guid ReportedBy, int BlockingFailures,
    DateTimeOffset OccurredAt) : IDomainEvent;
