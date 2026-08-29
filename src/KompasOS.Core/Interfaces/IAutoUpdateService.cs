using System;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC bölmə 1 — customer-side auto-update.
/// Onlarla store PC üzərində manual reinstall qaçmaq üçün: klient dövri olaraq yeni
/// signed release yoxlayır, endirir, checksum + Authenticode doğrulayır və restart-də
/// tətbiq edir. Root panel bu axını `system_limits.auto_update_enabled` ilə söndürə bilər.
/// </summary>
public interface IAutoUpdateService
{
    /// <summary>Vendor DB-dən yeni versiya olub-olmadığını yoxlayır.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default);

    /// <summary>Yeni versiyanı endirir, SHA-256 və Authenticode doğrulayır, staging qovluğuna qoyur.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<UpdatePreparation> DownloadAndPrepareAsync(UpdateCheckResult update, CancellationToken cancellationToken = default);

    /// <summary>
    /// Restart zamanı yeni exe-ni yerinə qoyur. Cari exe <c>%PROGRAMDATA%\KompasOS\Backup\</c>-a
    /// köçürülür ki, uğursuzluqda avtomatik rollback edilə bilsin.
    /// </summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task ApplyOnRestartAsync(UpdatePreparation prepared, CancellationToken cancellationToken = default);
}

/// <summary>Check nəticəsi — yeniləmə varmı, hansı versiya, endirmə linki.</summary>
public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    string? CurrentVersion,
    string? AvailableVersion,
    Uri? DownloadUrl,
    string? ExpectedSha256,
    string? Reason);

/// <summary>Endirilmiş və doğrulanmış paket — apply gözləyir.</summary>
public sealed record UpdatePreparation(
    string StagedFilePath,
    string Version,
    string Sha256,
    bool AuthenticodeVerified);
