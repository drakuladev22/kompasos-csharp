using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Branding;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Application.Branding;

/// <summary>
/// SPEC TENANT-1 Faza 2 (`tenant_branding.py` köçürməsi).
/// <para>
/// <b>Oxumaq İCAZƏ TƏLƏB ETMİR</b> — başlıq zolağı, splash, giriş ekranı istifadəçi seçilməmişdən əvvəl oxuyur.
/// <b>Yazmaq</b> Permission.CanManageSystemLimits tələb edir (brendinq həmin panelin bölməsidir).
/// </para>
/// </summary>
public sealed class TenantBrandingUseCase
{
    private readonly ITenantBrandingRepository _repo;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public TenantBrandingUseCase(
        ITenantBrandingRepository repo, IPermissionService permissions,
        IServerClock clock, IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _permissions = permissions;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    /// <summary>Cari brendinq — hər kəsə açıq. Sətir yoxdursa defolt qaytarılır.</summary>
    public async Task<TenantBranding> GetAsync(Guid tenantId, CancellationToken ct = default)
        => await _repo.GetAsync(TenantScope.Create(tenantId), tenantId, ct).ConfigureAwait(false) ?? TenantBranding.Default(tenantId);

    public async Task<BrandingUpdateResult> UpdateAsync(
        Guid tenantId, Guid actorId, string? companyName, byte[]? logoPng, string? accentColor,
        bool clearLogo = false, bool clearAccent = false, CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        if (!await _permissions.HasPermissionAsync(TenantScope.Create(tenantId), actorId, Permission.CanManageSystemLimits, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("branding.update.denied", actorId, auditScope, ct).ConfigureAwait(false);
            return new BrandingUpdateResult(BrandingOutcome.NotAuthorized, null, string.Empty);
        }

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new BrandingUpdateResult(BrandingOutcome.UntrustedClock, null, string.Empty);

        var branding = await _repo.GetAsync(TenantScope.Create(tenantId), tenantId, ct).ConfigureAwait(false)
            ?? TenantBranding.Default(tenantId);

        string warning;
        try
        {
            warning = branding.Update(companyName, logoPng, accentColor, clearLogo, clearAccent, actorId, now);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("branding.update.invalid", actorId, auditScope, ct).ConfigureAwait(false);
            return new BrandingUpdateResult(BrandingOutcome.InvalidInput, branding, string.Empty);
        }

        await _repo.SaveAsync(TenantScope.Create(tenantId), branding, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(branding.CollectEvents(), ct).ConfigureAwait(false);
        // Xəbərdarlıq audit səbəbi kimi qalır — «niyə ekran oxunmur?» sualı sonra izahsız qalmasın.
        await _audit.WriteAsync(
            warning.Length > 0 ? "branding.updated.with_warning" : "branding.updated", actorId, auditScope, ct).ConfigureAwait(false);
        return new BrandingUpdateResult(BrandingOutcome.Ok, branding, warning);
    }
}

public enum BrandingOutcome
{
    Ok = 0,
    NotAuthorized = 1,
    UntrustedClock = 2,
    InvalidInput = 3,
}

public sealed record BrandingUpdateResult(
    BrandingOutcome Outcome, TenantBranding? Branding, string AccessibilityWarning);
