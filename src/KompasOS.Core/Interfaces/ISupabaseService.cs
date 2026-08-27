using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Tenant-səviyyəli Supabase əlaqəsi üçün abstraksiya (SPEC Faza 7).
/// Faktiki üzvləri CSHARP-1 FAZA 5-də doldurulur. Hələlik DI-in bağlana biləcəyi marker.
/// </summary>
public interface ISupabaseService
{
    /// <summary>Tenant DB-yə əlaqənin sağlam olub-olmadığını yoxlayır.</summary>
    Task<HealthCheckResult> HealthCheckAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// <see cref="ISupabaseService.HealthCheckAsync"/> nəticəsi. Uğursuz halda xam mesajı
/// istifadəçiyə göstərmirik — SPEC-də deyilən "konkret xəta mesajları" bərpa ekranında verilir.
/// </summary>
public sealed record HealthCheckResult(bool IsHealthy, string? DiagnosticMessage);
