using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Vendor;

namespace KompasOS.Core.Interfaces;

/// <summary>SPEC bölmə 8 — Tenant → mərkəzi vendor server sorğusunun nəticəsi.</summary>
public sealed record VendorLicenseVerification(
    TenantSubscriptionStatus Status,
    DateTimeOffset NextCheckAt,
    int GraceDays);

/// <summary>SPEC bölmə 8 — Vendor tərəfdən tenant-a gələn "broadcast" komandaları.</summary>
public sealed record VendorBroadcastEnvelope(
    UpdateBroadcast? PendingUpdate,
    bool KillSwitchPending,
    DateTimeOffset? KillSwitchEffectiveAt,
    string? DataExportUrl);

/// <summary>
/// SPEC bölmə 8 — Tenant tərəfdən MƏRKƏZI vendor server-ə çağırış körpüsü.
/// <para>
/// <b>Bu bir OUTBOUND port-dur (tenant → vendor):</b> Master License Panel-in HANDLER-i deyil,
/// müştəri tərəfli klient (mTLS klient sertifikatı ilə vendor server-ə çıxır). Handler tərəf
/// vendor DB-də <see cref="IVendorSubscriptionRepository"/> ilə oxuyur.
/// </para>
/// </summary>
public interface IVendorLicenseClient
{
    /// <summary>Tenant öz lisenziyasının statusunu vendor server-dən yoxlayır (Force Sync).</summary>
    Task<VendorLicenseVerification> VerifyLicenseAsync(Guid tenantId, string licenseKey, CancellationToken ct = default);

    /// <summary>Aqreqasiya edilmiş telemetriya göndərir. PII qadağa — bax <see cref="VendorTelemetry"/>.</summary>
    Task ReportTelemetryAsync(VendorTelemetry telemetry, CancellationToken ct = default);

    /// <summary>Gözləyən broadcast (force-update / kill-switch bildirişi) varsa qaytarır.</summary>
    Task<VendorBroadcastEnvelope> CheckForBroadcastAsync(Guid tenantId, CancellationToken ct = default);
}
