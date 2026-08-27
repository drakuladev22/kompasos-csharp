using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 7 — <c>kompasos.config</c> (AES-256-GCM ilə şifrəli, Python Fernet-ekvivalenti).
/// Tenant Supabase URL/anon açar, mərkəzi vendor DSN, cihaz UUID və s. saxlayır.
/// </summary>
public interface IConfigManager
{
    /// <summary>Fayl mövcuddursa yükləyir, açıq mətn olaraq qaytarır.</summary>
    Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Fayl mövcuddur?</summary>
    bool Exists { get; }

    /// <summary>Config faylının tam yolu (deyilən diaqnostika üçün).</summary>
    string ConfigFilePath { get; }
}

public sealed record KompasConfig(
    string TenantSupabaseUrl,
    string TenantSupabaseAnonKey,
    string? VendorSupabaseUrl,
    string? VendorSupabaseAnonKey,
    string DeviceUuid);
