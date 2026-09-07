using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Catalog;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Tests;

/// <summary>
/// Manual cərimə testləri üçün minimal kataloq qoşması.
///
/// <para>
/// <b>Niyə lazım oldu:</b> manual cərimənin məbləği artıq KATALOQDAN gəlir (anti-fraud) —
/// `FineIssuanceUseCase` növü oxuyur, `AmountForNewFine()` ilə deaktiv növü bloklayır və
/// çağıranın göndərdiyi məbləğ kataloqla üst-üstə düşməsə açıq istisna atır. Əvvəl belə
/// yoxlama YOX idi: operator sərbəst məbləğ yaza bilirdi.
/// </para>
/// <para>
/// Yalnız <c>GetFineTypeAsync</c> real cavab verir — qalan üzvlər bu testlərdə istifadə
/// olunmur və çağırılsalar AÇIQ istisna atır (sükutla boş qaytarmaq testin nəyi sınadığını
/// gizlədərdi).
/// </para>
/// </summary>
internal sealed class StubFineTypeCatalog : ICatalogRepository
{
    private readonly Dictionary<Guid, FineTypeCatalogItem> _types = new();

    /// <summary>Verilmiş id üçün aktiv növ qeyd edir.</summary>
    public StubFineTypeCatalog With(Guid id, Guid tenantId, decimal amount, string name = "Test növü", bool active = true)
    {
        var item = new FineTypeCatalogItem(id, tenantId, name, new Money(amount));
        if (!active) item.Deactivate();
        _types[id] = item;
        return this;
    }

    public Task<FineTypeCatalogItem?> GetFineTypeAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_types.TryGetValue(id, out var v) ? v : null);

    // ─── İstifadə olunmayan üzvlər — fail-loud ───────────────────────────────
    private static T Unsupported<T>([System.Runtime.CompilerServices.CallerMemberName] string? member = null) =>
        throw new NotSupportedException($"{member} bu qoşmada dəstəklənmir.");

    public Task<WorkMode?> GetWorkModeAsync(Guid id, CancellationToken ct = default) => Unsupported<Task<WorkMode?>>();
    public Task<IReadOnlyList<WorkMode>> ListWorkModesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default) => Unsupported<Task<IReadOnlyList<WorkMode>>>();
    public Task SaveWorkModeAsync(WorkMode entry, CancellationToken ct = default) => Unsupported<Task>();
    public Task<IReadOnlyList<FineTypeCatalogItem>> ListFineTypesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default) => Unsupported<Task<IReadOnlyList<FineTypeCatalogItem>>>();
    public Task SaveFineTypeAsync(FineTypeCatalogItem entry, CancellationToken ct = default) => Unsupported<Task>();
    public Task<LeaveTypeCatalogItem?> GetLeaveTypeAsync(Guid id, CancellationToken ct = default) => Unsupported<Task<LeaveTypeCatalogItem?>>();
    public Task<IReadOnlyList<LeaveTypeCatalogItem>> ListLeaveTypesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default) => Unsupported<Task<IReadOnlyList<LeaveTypeCatalogItem>>>();
    public Task SaveLeaveTypeAsync(LeaveTypeCatalogItem entry, CancellationToken ct = default) => Unsupported<Task>();
}
