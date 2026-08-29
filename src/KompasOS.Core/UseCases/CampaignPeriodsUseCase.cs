using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Campaigns;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC v2 Faza 6.4 — kampaniya dövrlərinin idarəetməsi (Python <c>campaign_periods.py</c> köçürməsi).
/// <para>
/// «Root/CEO daxil edir» — <see cref="Permission.CanManageCampaignPeriods"/> flag-i.
/// Siyahı da EYNİ flag arxasındadır: kampaniya planı həssas HR məlumatıdır.
/// </para>
/// </summary>
public sealed class CampaignPeriodsUseCase
{
    private readonly ICampaignPeriodRepository _repo;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public CampaignPeriodsUseCase(
        ICampaignPeriodRepository repo, IPermissionService permissions,
        IServerClock clock, IAuditLog audit)
    {
        _repo = repo; _permissions = permissions; _clock = clock; _audit = audit;
    }

    public async Task<CampaignPeriod> CreatePeriodAsync(
        Guid tenantId, Guid actorId, string name, DateOnly startDate, DateOnly endDate,
        CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, "campaign.create", ct).ConfigureAwait(false);
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);

        // Domain aqreqatı ad+tarix validasiyasını edir — istisna use case-dən buraxılır.
        var period = new CampaignPeriod(Guid.NewGuid(), tenantId, name, startDate, endDate, actorId, now);
        await _repo.SaveAsync(scope, period, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"campaign.created:{period.Id}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        return period;
    }

    public async Task<IReadOnlyList<CampaignPeriod>> ListPeriodsAsync(
        Guid tenantId, Guid actorId, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, "campaign.list", ct).ConfigureAwait(false);
        return await _repo.ListAsync(scope, includeInactive: true, ct).ConfigureAwait(false);
    }

    public async Task DeactivatePeriodAsync(
        Guid tenantId, Guid actorId, Guid periodId, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, "campaign.deactivate", ct).ConfigureAwait(false);
        var period = await _repo.GetAsync(scope, periodId, ct).ConfigureAwait(false);
        if (period is null || period.TenantId != tenantId)
            throw new InvalidOperationException($"Kampaniya dövrü tapılmadı: {periodId}");
        period.Deactivate();
        await _repo.SaveAsync(scope, period, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"campaign.deactivated:{periodId}", actorId, TenantScope.Root, ct).ConfigureAwait(false);
    }

    private async Task RequireAsync(TenantScope scope, Guid actorId, string auditKey, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(scope, actorId, Permission.CanManageCampaignPeriods, ct).ConfigureAwait(false))
            return;
        await _audit.WriteAsync($"{auditKey}.denied", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException("«can_manage_campaign_periods» səlahiyyəti yoxdur.");
    }
}

/// <summary>Kampaniya dövrləri repository portu.
/// <remarks>Wave 10 B: köhnə imza [Obsolete] — TenantScope-a keç.</remarks></summary>
public interface ICampaignPeriodRepository
{
    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<CampaignPeriod?> GetAsync(Guid id, CancellationToken ct = default);
    Task<CampaignPeriod?> GetAsync(TenantScope tenantScope, Guid id, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetAsync(id, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<CampaignPeriod>> ListAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default);
    Task<IReadOnlyList<CampaignPeriod>> ListAsync(TenantScope tenantScope, bool includeInactive, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListAsync(tenantScope?.TenantId ?? Guid.Empty, includeInactive, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task SaveAsync(CampaignPeriod period, CancellationToken ct = default);
    Task SaveAsync(TenantScope tenantScope, CampaignPeriod period, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveAsync(period, ct);
#pragma warning restore CS0618
    }
}
