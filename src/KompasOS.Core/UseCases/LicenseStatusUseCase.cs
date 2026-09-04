using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Licensing;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.Licensing;

/// <summary>
/// SPEC Faza 3.11 — Lisenziya statusuna baxış, 15 dəqiqəlik keş + "İndi Yoxla" məcburi yeniləmə.
/// <para>
/// <b>Niyə 15 dəqiqəlik keş:</b> hər ekran açılışında/naviqasiyada <c>license_tenants</c>
/// sorğusu vermək lazımsız DB yükü yaradar — status 15 dəqiqədən tez-tez dəyişmir (Python
/// <c>LicenseStatusUseCase</c>-in "Force Sync" düyməsi bunun ÜÇÜN var, bax
/// <see cref="ForceRefreshAsync"/>).
/// </para>
/// <para>
/// <b>Untrusted clock zamanı köhnəlmiş keş üstün tutulur:</b> saat geri çəkilmiş ola bilər
/// (manipulyasiya) — bu halda YENİ hesablama aparmaq "Expired" statusunu süni şəkildə
/// "Active"-ə çevirə bilər. TRUSTED vaxtla hesablanmış köhnə keş, ETİBARSIZ "indi"-dən
/// TƏHLÜKƏSİZDİR. Keş də yoxdursa, status hesablanması RƏDD EDİLİR (sükutla "Active" fərz
/// edilmir).
/// </para>
/// </summary>
public sealed class LicenseStatusUseCase
{
    public static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(15);

    private readonly ILicenseTenantRepository _repo;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;
    private readonly ConcurrentDictionary<Guid, CacheEntry> _cache = new();

    public LicenseStatusUseCase(ILicenseTenantRepository repo, IServerClock clock, IAuditLog audit)
    {
        _repo = repo;
        _clock = clock;
        _audit = audit;
    }

    /// <summary>Keşdən oxuyur, köhnəlibsə DB-dən yeniləyir.</summary>
    public Task<LicenseStatus> GetStatusAsync(Guid tenantId, CancellationToken ct = default) =>
        ResolveAsync(tenantId, forceRefresh: false, ct);

    /// <summary>"İndi Yoxla" düyməsi — keşi keçərsiz sayıb DƏRHAL DB-dən oxuyur.</summary>
    public Task<LicenseStatus> ForceRefreshAsync(Guid tenantId, CancellationToken ct = default) =>
        ResolveAsync(tenantId, forceRefresh: true, ct);

    private async Task<LicenseStatus> ResolveAsync(Guid tenantId, bool forceRefresh, CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var hasCache = _cache.TryGetValue(tenantId, out var cached);

        if (!forceRefresh && hasCache && now - cached!.CachedAt < CacheDuration)
            return cached.Status;

        if (trust == TimeTrustLevel.Untrusted)
        {
            if (hasCache)
            {
                await _audit.WriteAsync("license.status.stale_cache_untrusted_clock", null, auditScope, ct)
                    .ConfigureAwait(false);
                return cached!.Status;
            }
            await _audit.WriteAsync("license.status.untrusted_clock_no_cache", null, auditScope, ct)
                .ConfigureAwait(false);
            throw new InvalidOperationException(
                "Server vaxtı doğrulanmayıb və keşlənmiş lisenziya statusu yoxdur — status hesablana bilmir.");
        }

        var record = await _repo.GetAsync(tenantId, ct).ConfigureAwait(false);
        if (record is null)
        {
            await _audit.WriteAsync("license.status.not_found", null, auditScope, ct).ConfigureAwait(false);
            throw new InvalidOperationException($"Tenant üçün lisenziya qeydi tapılmadı: {tenantId}");
        }

        var status = LicenseStatus.Evaluate(
            tenantId, record.ExpiresAt, record.GraceDays, record.IsBlockedByVendor, now);
        _cache[tenantId] = new CacheEntry(status, now);
        await _audit.WriteAsync($"license.status.refreshed:{status.State}", null, auditScope, ct).ConfigureAwait(false);
        return status;
    }

    private sealed record CacheEntry(LicenseStatus Status, DateTimeOffset CachedAt);
}

/// <summary><c>license_tenants</c> sətrinin xam görüntüsü — VENDOR yazır, tenant YALNIZ oxuyur.</summary>
public sealed record LicenseTenantRecord(
    Guid TenantId,
    DateTimeOffset ExpiresAt,
    int GraceDays,
    bool IsBlockedByVendor,
    DateTimeOffset? LastPaymentAt);

/// <summary>
/// SPEC Faza 3.11 — <c>set_status</c> metodu QƏSDƏN YOXDUR (bax <see cref="LicenseStatusUseCase"/>
/// başlığı): bu port YALNIZ oxu təmin edir, statusu yazan kod Vendor Developer Panelindədir.
/// </summary>
public interface ILicenseTenantRepository
{
    Task<LicenseTenantRecord?> GetAsync(Guid tenantId, CancellationToken cancellationToken = default);
}
