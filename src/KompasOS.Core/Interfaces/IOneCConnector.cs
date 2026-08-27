using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 7 — 1C connector Strategy Pattern (3 tip).
/// ROOT parametr <c>one_c_connector_type</c> seçir hansı impl DI-dən götürülməli.
/// YALNIZ mövcud bal/satış-sinxronizasiyası — SPEC-dəki 1C-sınırı.
/// </summary>
public interface IOneCConnector
{
    /// <summary>Bu connector tipinin qısa adı: "Http", "Com", "File".</summary>
    string TypeCode { get; }

    Task SyncSalesPointsAsync(System.Guid tenantId, CancellationToken cancellationToken = default);
}
