using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Catalog;
using KompasOS.Core.UseCases;

namespace KompasOS.UI.Tests;

/// <summary>
/// İcazə axını testləri üçün minimal İCAZƏ NÖVÜ kataloqu.
///
/// <para>
/// <b>Niyə lazım oldu:</b> güzəşt müddəti artıq çağırandan qəbul edilmir —
/// <c>LeaveVerificationUseCase.OpenLeaveAsync</c> onu <c>leaveTypeId</c> üzrə KATALOQDAN
/// oxuyur (anti-fraud: kiosk ekranında aktor işçinin özüdür və əvvəl rəqəmi o yazırdı).
/// Testlərin isə hər halda konkret güzəşt dəyərinə ehtiyacı var.
/// </para>
/// <para>
/// <b>Niyə vəziyyətsizdir:</b> müddət id-nin İÇİNDƏ kodlaşdırılıb
/// (<see cref="OfMinutes"/>) — belədə hər test sinfi ayrıca «qeydiyyat» qurmadan
/// <c>leaveTypeId: StubLeaveTypeCatalog.OfMinutes(30)</c> yaza bilir və eyni nüsxəni
/// paylaşmaq məcburiyyəti aradan qalxır. Alternativ (dictionary + Register) hər fixture-a
/// əlavə bağ tələb edirdi və testləri bir-birinə ilişdirirdi.
/// </para>
/// <para>
/// Yalnız <c>GetLeaveTypeAsync</c> real cavab verir — qalan üzvlər çağırılsa AÇIQ istisna
/// atır (sükutla boş qaytarmaq testin nəyi sınadığını gizlədərdi).
/// </para>
/// </summary>
internal sealed class StubLeaveTypeCatalog : ICatalogRepository
{
    /// <summary>Verilmiş müddəti daşıyan növ id-si — «10 dəq» → <c>0000000a-...</c>.</summary>
    public static Guid OfMinutes(int minutes) => new(minutes, 0, 0, new byte[8]);

    private static int MinutesOf(Guid id) => BitConverter.ToInt32(id.ToByteArray(), 0);

    /// <summary>Deaktiv növü təqlid edir — bu id üçün kataloq NULL qaytarır.</summary>
    public static readonly Guid Missing = new("dddddddd-dead-dead-dead-dddddddddddd");

    public Task<LeaveTypeCatalogItem?> GetLeaveTypeAsync(TenantScope tenantScope, Guid id, CancellationToken ct = default)
    {
        if (id == Missing) return Task.FromResult<LeaveTypeCatalogItem?>(null);
        var minutes = MinutesOf(id);
        if (minutes < 0) return Task.FromResult<LeaveTypeCatalogItem?>(null);
        return Task.FromResult<LeaveTypeCatalogItem?>(
            new LeaveTypeCatalogItem(id, tenantScope.TenantId, $"Test növü {minutes} dəq", minutes));
    }

    // ─── İstifadə olunmayan üzvlər — fail-loud ───────────────────────────────
    private static T Unsupported<T>([System.Runtime.CompilerServices.CallerMemberName] string? member = null) =>
        throw new NotSupportedException($"{member} bu qoşmada dəstəklənmir.");

    public Task<LeaveTypeCatalogItem?> GetLeaveTypeAsync(Guid id, CancellationToken ct = default) => Unsupported<Task<LeaveTypeCatalogItem?>>();
    public Task<WorkMode?> GetWorkModeAsync(Guid id, CancellationToken ct = default) => Unsupported<Task<WorkMode?>>();
    public Task<IReadOnlyList<WorkMode>> ListWorkModesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default) => Unsupported<Task<IReadOnlyList<WorkMode>>>();
    public Task SaveWorkModeAsync(WorkMode entry, CancellationToken ct = default) => Unsupported<Task>();
    public Task<FineTypeCatalogItem?> GetFineTypeAsync(Guid id, CancellationToken ct = default) => Unsupported<Task<FineTypeCatalogItem?>>();
    public Task<IReadOnlyList<FineTypeCatalogItem>> ListFineTypesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default) => Unsupported<Task<IReadOnlyList<FineTypeCatalogItem>>>();
    public Task SaveFineTypeAsync(FineTypeCatalogItem entry, CancellationToken ct = default) => Unsupported<Task>();
    /// <summary>
    /// Kiosk ekranı işçiyə növ SEÇDİRİR — siyahı buradan gəlir. Boş siyahı da real haldır
    /// (HR kataloqu doldurmayıb) və ekran onu ayrıca mesajla göstərməlidir.
    /// </summary>
    public IReadOnlyList<int> SelectableMinutes { get; set; } = new[] { 15, 30 };

    public Task<IReadOnlyList<LeaveTypeCatalogItem>> ListLeaveTypesAsync(TenantScope tenantScope, bool includeInactive, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<LeaveTypeCatalogItem>>(
            SelectableMinutes
                .Select(m => new LeaveTypeCatalogItem(OfMinutes(m), tenantScope.TenantId, $"Test növü {m} dəq", m))
                .ToList());

    public Task<IReadOnlyList<LeaveTypeCatalogItem>> ListLeaveTypesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default) => Unsupported<Task<IReadOnlyList<LeaveTypeCatalogItem>>>();
    public Task SaveLeaveTypeAsync(LeaveTypeCatalogItem entry, CancellationToken ct = default) => Unsupported<Task>();
}
