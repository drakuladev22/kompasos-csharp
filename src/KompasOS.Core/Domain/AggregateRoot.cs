using System.Collections.Generic;

namespace KompasOS.Core.Domain;

/// <summary>
/// Domen entity-ləri hadisələri DƏRHAL yaymır — burada toplayır, use case
/// commit-dən SONRA <see cref="CollectEvents"/> ilə götürüb dispatcher-ə verir.
///
/// **NIYƏ RECORD-ETMƏ + COLLECT DUAL-STEP:** Save uğursuz olsa hadisə heç
/// vaxt yayılmır. `RecordEvent`-dən sonra dərhal yaymaq strategiyası
/// tranzaksiya rollback halında "hadisə yayıldı, DB-də dəyişiklik yoxdur"
/// tutarsızlığı yaradır. Use case ardıcıllığı: (1) mutate → (2) save → (3) collect+dispatch.
/// </summary>
public abstract class AggregateRoot
{
    private readonly List<IDomainEvent> _pendingEvents = new();

    protected void RecordEvent(IDomainEvent evt) => _pendingEvents.Add(evt);

    /// <summary>
    /// Toplanmış hadisələri qaytarır və buffer-i təmizləyir. Aggregate-in ömrü
    /// boyunca bir dəfə çağırılmalıdır — ikinci çağırışdan boş nəticə gəlir.
    /// </summary>
    public IReadOnlyList<IDomainEvent> CollectEvents()
    {
        if (_pendingEvents.Count == 0) return System.Array.Empty<IDomainEvent>();
        var snapshot = _pendingEvents.ToArray();
        _pendingEvents.Clear();
        return snapshot;
    }

    /// <summary>
    /// SAGA KOMPENSASİYASI: toplanmış hadisələr YAYILMADAN atılır. Geri alınmış addımın
    /// hadisəsi dinləyicilərə çatsaydı, "cərimə yaradıldı" bildirişi DB-də olmayan cərimə
    /// üçün gedərdi (Python `undo_update_status` → `request.discard_events()`).
    /// </summary>
    public void DiscardEvents() => _pendingEvents.Clear();
}

/// <summary>Bütün domen hadisələrinin ortaq marker interface-i.</summary>
public interface IDomainEvent
{
    System.DateTimeOffset OccurredAt { get; }
}
