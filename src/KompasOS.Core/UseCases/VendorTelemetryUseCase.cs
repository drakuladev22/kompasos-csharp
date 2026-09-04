using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Vendor;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Application.Vendor;

/// <summary>
/// SPEC bölmə 8 — Tenant tərəfdə aqreqasiya edilmiş telemetriyanın Vendor-a göndərilməsi.
/// <para>
/// <b>PII kompilyasiya-vaxtı təminatı:</b> bu UC yalnız <see cref="int"/> sayğaclar qəbul edir.
/// <see cref="VendorTelemetry"/> tipinin özündə də employee/PII sahələri qəyd olunmayıb — bax
/// aqreqatın tip başlığı.
/// </para>
/// <para>
/// <b>Niyə bu UC lazımdır (birbaşa <see cref="IVendorLicenseClient.ReportTelemetryAsync"/> əvəzinə):</b>
/// klient sadəcə wire-göndərmə edir; UC (1) UTC pəncərəsi validasiyası, (2) yerli audit yazısı və
/// (3) uğursuzluqda retry qərarı üçün bir yerdəyəm.
/// </para>
/// </summary>
public sealed class VendorTelemetryUseCase
{
    private readonly IVendorTelemetryRepository _localRepo;
    private readonly IVendorLicenseClient _client;
    private readonly IServerClock _clock;
    private readonly IAuditLog _localAudit;

    public VendorTelemetryUseCase(
        IVendorTelemetryRepository localRepo,
        IVendorLicenseClient client,
        IServerClock clock,
        IAuditLog localAudit)
    {
        _localRepo = localRepo;
        _client = client;
        _clock = clock;
        _localAudit = localAudit;
    }

    /// <summary>
    /// Pəncərəni aqreqasiya edir, yerli DB-yə yazır və vendor-a göndərir.
    /// <b>QƏSDƏN int-only parametrlər</b> — bax UC başlığı (PII kompilyasiya vaxtı təminatı).
    /// </summary>
    public async Task<VendorTelemetryResult> ReportAsync(
        Guid tenantId,
        DateTimeOffset periodStart, DateTimeOffset periodEnd,
        int dailyActiveUsers, int totalFinesIssued, int syncConflicts, int crashCount,
        string appVersion, CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (_, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _localAudit.WriteAsync("vendor.telemetry.untrusted_clock", null, auditScope, ct).ConfigureAwait(false);
            return new VendorTelemetryResult(VendorTelemetryOutcome.UntrustedClock, null);
        }

        VendorTelemetry telemetry;
        try
        {
            telemetry = new VendorTelemetry(
                Guid.NewGuid(), tenantId, periodStart, periodEnd,
                dailyActiveUsers, totalFinesIssued, syncConflicts, crashCount, appVersion);
        }
        catch (InvalidOperationException)
        {
            return new VendorTelemetryResult(VendorTelemetryOutcome.InvalidPeriod, null);
        }

        await _localRepo.WriteAsync(telemetry, ct).ConfigureAwait(false);
        await _client.ReportTelemetryAsync(telemetry, ct).ConfigureAwait(false);
        await _localAudit.WriteAsync($"vendor.telemetry.sent:{tenantId}:{periodEnd:O}", null, auditScope, ct)
            .ConfigureAwait(false);
        return new VendorTelemetryResult(VendorTelemetryOutcome.Ok, telemetry);
    }

    /// <summary>
    /// Master License Panel-in tenant sətri üçün son N pəncərənin aqreqatını qaytarır.
    /// Yalnız <see cref="VendorTelemetry"/> (PII-siz sayğaclar) — heç bir PII sızmasına yol yoxdur.
    /// </summary>
    public Task<IReadOnlyList<VendorTelemetry>> QueryAsync(
        Guid tenantId, DateTimeOffset since, CancellationToken ct = default) =>
        _localRepo.QueryAsync(tenantId, since, ct);

    /// <summary>
    /// "Bütün tenant-lar" filtri üçün — per-tenant N çağırışı əvəz edən tək query.
    /// Nəticə tenant üzrə qruplaşdırılmır; UI ViewModel <c>.GroupBy(t =&gt; t.TenantId)</c> edir.
    /// </summary>
    public Task<IReadOnlyList<VendorTelemetry>> QueryAllTenantsAsync(
        DateTimeOffset since, CancellationToken ct = default) =>
        _localRepo.QueryAllTenantsAsync(since, ct);
}

public enum VendorTelemetryOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    InvalidPeriod = 2,
}

public sealed record VendorTelemetryResult(
    VendorTelemetryOutcome Outcome, VendorTelemetry? Telemetry);
