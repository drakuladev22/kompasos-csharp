using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace KompasOS.Core.Domain.Offboarding;

/// <summary>SPEC v2 Faza 3.4 — <c>employee_offboarding_checklists.status</c> DB CHECK ilə eyni.</summary>
public enum OffboardingStatus
{
    InProgress = 0,
    Completed = 1,
}

/// <summary>SPEC v2 Faza 3.4 — checklist bəndinin kateqoriyası (DB `CHECK` ilə eyni).</summary>
public enum ChecklistItemCategory
{
    Equipment = 0,
    Settlement = 1,
    ExitInterview = 2,
}

/// <summary><c>is_blocking</c> bəndlər həll olunmadan checklist tamamlana bilməz.</summary>
public sealed class ChecklistNotCompletableException : InvalidOperationException
{
    public ChecklistNotCompletableException(string message) : base(message) { }
}

/// <summary>SPEC v2 Faza 3.4 — Offboarding checklist-in bir bəndi. Aqreqat DEYİL — valideynlə birlikdə yaşayır.</summary>
public sealed class OffboardingChecklistItem
{
    public const int MinItemTextLength = 3;

    public OffboardingChecklistItem(
        Guid itemId, Guid tenantId, Guid checklistId,
        int positionNo, ChecklistItemCategory category, string itemText,
        DateTimeOffset createdAt, DateTimeOffset updatedAt,
        bool? passed = null, bool isBlocking = false, string? notes = null)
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
        ChecklistId = checklistId;
        PositionNo = positionNo;
        Category = category;
        ItemText = cleaned;
        IsBlocking = isBlocking;
        Passed = passed;
        Notes = CleanOptional(notes);
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid ChecklistId { get; }
    public int PositionNo { get; }
    public ChecklistItemCategory Category { get; }
    public string ItemText { get; }
    public bool IsBlocking { get; }
    public bool? Passed { get; private set; }
    public string? Notes { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public bool IsAnswered => Passed.HasValue;

    /// <summary>Checklist-in bağlanmasını gecikdirirmi. Cavabsız (<c>null</c>) VƏ <c>false</c> —
    /// hər ikisi bağlayıcıdır: «hələ yoxlanılmayıb» «avadanlıq geri qaytarıldı» demək DEYİL.
    /// <see cref="FieldReports.FieldReportChecklistItem.IsBlockingFailure"/>-dən FƏRQ budur.</summary>
    public bool BlocksCompletion => IsBlocking && Passed != true;

    public void Answer(bool passed, DateTimeOffset now, string? notes = null)
    {
        RequireUtc(now, nameof(now));
        Passed = passed;
        if (notes is not null) Notes = CleanOptional(notes);
        UpdatedAt = now;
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
/// SPEC v2 Faza 3.4 — İşdən-çıxma checklist-i (Python <c>offboarding_checklist.py</c> köçürməsi).
/// <para>
/// <b>Deaktivasiyanı BLOKLAMIR</b> — «işdən çıxarma hüquqi faktdır» prinsipi (CLAUDE.md).
/// Deaktivasiya uğurla bitdikdən SONRA <see cref="OffboardingStatus.InProgress"/> yaradılır.
/// </para>
/// <para>
/// <b>Amma öz tamamlanmasını BLOKLAYIR:</b> <see cref="Complete"/> is_blocking bəndlər həll
/// olunmadıqda rədd edir. Sahə auditindən FƏRQ: burada «düzəliş tapşırığı» mexanizmi YOXDUR —
/// bloklanan bənd yalnız checklist-i gecikdirməklə görünən qalır.
/// </para>
/// </summary>
public sealed class EmployeeOffboardingChecklist : AggregateRoot
{
    public EmployeeOffboardingChecklist(
        Guid checklistId, Guid tenantId, Guid employeeId, Guid initiatedBy,
        DateTimeOffset createdAt, DateTimeOffset updatedAt,
        IEnumerable<OffboardingChecklistItem>? items = null,
        OffboardingStatus status = OffboardingStatus.InProgress,
        Guid? completedBy = null, DateTimeOffset? completedAt = null)
    {
        RequireUtc(createdAt, nameof(createdAt));
        RequireUtc(updatedAt, nameof(updatedAt));
        if (completedAt is DateTimeOffset cat) RequireUtc(cat, nameof(completedAt));

        Id = checklistId;
        TenantId = tenantId;
        EmployeeId = employeeId;
        InitiatedBy = initiatedBy;
        _items = new List<OffboardingChecklistItem>(items ?? Array.Empty<OffboardingChecklistItem>());
        Status = status;
        CompletedBy = completedBy;
        CompletedAt = completedAt;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid EmployeeId { get; }
    public Guid InitiatedBy { get; }

    private readonly List<OffboardingChecklistItem> _items;
    public IReadOnlyList<OffboardingChecklistItem> Items => new ReadOnlyCollection<OffboardingChecklistItem>(_items);

    public OffboardingStatus Status { get; private set; }
    public Guid? CompletedBy { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyList<OffboardingChecklistItem> BlockingOpenItems =>
        _items.Where(i => i.BlocksCompletion).ToArray();
    public bool IsCompletable => BlockingOpenItems.Count == 0;

    public OffboardingChecklistItem AnswerItem(Guid itemId, bool passed, DateTimeOffset now, string? notes = null)
    {
        RequireUtc(now, nameof(now));
        if (Status == OffboardingStatus.Completed)
            throw new InvalidOperationException(
                "Tamamlanmış checklist-in bəndi dəyişdirilə bilməz.");
        foreach (var item in _items)
        {
            if (item.Id == itemId)
            {
                item.Answer(passed, now, notes);
                UpdatedAt = now;
                return item;
            }
        }
        throw new InvalidOperationException("Checklist bəndi tapılmadı.");
    }

    /// <summary>Checklist-i bağlayır. is_blocking bəndlər həll olunmayıbsa rədd edir.</summary>
    public void Complete(Guid completedBy, DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        if (Status == OffboardingStatus.Completed)
            throw new InvalidOperationException("Checklist artıq tamamlanıb.");
        var blocking = BlockingOpenItems;
        if (blocking.Count > 0)
        {
            var names = string.Join(", ", blocking.Select(i => i.ItemText));
            throw new ChecklistNotCompletableException(
                $"Bağlayıcı bəndlər hələ həll olunmayıb: {names}");
        }
        Status = OffboardingStatus.Completed;
        CompletedBy = completedBy;
        CompletedAt = now;
        UpdatedAt = now;
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}
