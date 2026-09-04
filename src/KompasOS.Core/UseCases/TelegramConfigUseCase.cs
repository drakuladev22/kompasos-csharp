using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Notifications;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Application.Notifications;

/// <summary>
/// SPEC CHAT-1 Faza 3 — Telegram konfiqurasiya idarəçiliyi (`telegram_config.py` köçürməsi).
/// <para>
/// <b>Struktur qaydalar:</b> yalnız Root (Permission.CanManageTelegramConfig + rol=Root, ikinci qat);
/// köhnə sətir SİLİNMİR, arxivlənir; token AUDITƏ maskalanmış düşür — plain-text heç vaxt.
/// </para>
/// </summary>
public sealed class TelegramConfigUseCase
{
    private readonly ITelegramConfigRepository _repo;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public TelegramConfigUseCase(
        ITelegramConfigRepository repo, IPermissionService permissions,
        IServerClock clock, IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _permissions = permissions;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    /// <summary>Root panelinin gördüyü ayarlar — TOKEN MASKALANMIŞ. Sətir yoxdursa BOŞ aqreqat.</summary>
    public async Task<TelegramConfigResult> GetAsync(Guid tenantId, Guid actorId, CancellationToken ct = default)
    {
        if (!await _permissions.HasPermissionAsync(TenantScope.Create(tenantId), actorId, Permission.CanManageTelegramConfig, ct).ConfigureAwait(false))
            return new TelegramConfigResult(TelegramConfigOutcome.NotAuthorized, null);
        var cfg = await _repo.GetAsync(TenantScope.Create(tenantId), tenantId, ct).ConfigureAwait(false) ?? TelegramConfig.Empty(tenantId);
        return new TelegramConfigResult(TelegramConfigOutcome.Ok, cfg);
    }

    /// <summary>Yeni token/chat ID yazır. Mövcud sətir varsa arxivlənir (repository işidir).</summary>
    public async Task<TelegramConfigResult> ReplaceAsync(
        Guid tenantId, Guid actorId, string botToken, string chatId, bool? isActive,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        if (!await _permissions.HasPermissionAsync(TenantScope.Create(tenantId), actorId, Permission.CanManageTelegramConfig, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("telegram.replace.denied", actorId, auditScope, ct).ConfigureAwait(false);
            return new TelegramConfigResult(TelegramConfigOutcome.NotAuthorized, null);
        }

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("telegram.replace.untrusted_clock", actorId, auditScope, ct).ConfigureAwait(false);
            return new TelegramConfigResult(TelegramConfigOutcome.UntrustedClock, null);
        }

        var cfg = await _repo.GetAsync(TenantScope.Create(tenantId), tenantId, ct).ConfigureAwait(false) ?? TelegramConfig.Empty(tenantId);
        TelegramReplacementIntent intent;
        try
        {
            intent = cfg.Replace(botToken, chatId, isActive, actorId, now);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("telegram.replace.invalid_input", actorId, auditScope, ct).ConfigureAwait(false);
            return new TelegramConfigResult(TelegramConfigOutcome.InvalidInput, cfg);
        }

        await _repo.SaveReplacementAsync(TenantScope.Create(tenantId), tenantId, intent, actorId, now, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(cfg.CollectEvents(), ct).ConfigureAwait(false);
        // AUDİT MƏTNİ TOKEN DAŞIMIR — yalnız «dəyişdirildi» faktı.
        await _audit.WriteAsync(
            intent.ReplacedExisting ? "telegram.config.replaced" : "telegram.config.created", actorId, auditScope, ct).ConfigureAwait(false);
        return new TelegramConfigResult(TelegramConfigOutcome.Ok, cfg);
    }

    /// <summary>Aktiv/deaktiv keçidi — token toxunulmur (Root botu müvəqqəti söndürə bilməlidir).</summary>
    public async Task<TelegramConfigResult> SetActiveAsync(
        Guid tenantId, Guid actorId, bool isActive, CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        if (!await _permissions.HasPermissionAsync(TenantScope.Create(tenantId), actorId, Permission.CanManageTelegramConfig, ct).ConfigureAwait(false))
            return new TelegramConfigResult(TelegramConfigOutcome.NotAuthorized, null);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new TelegramConfigResult(TelegramConfigOutcome.UntrustedClock, null);

        var cfg = await _repo.GetAsync(TenantScope.Create(tenantId), tenantId, ct).ConfigureAwait(false);
        if (cfg is null)
            return new TelegramConfigResult(TelegramConfigOutcome.NotConfigured, null);

        cfg.SetActive(isActive, actorId, now);
        await _repo.SetActiveAsync(TenantScope.Create(tenantId), tenantId, isActive, actorId, now, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(cfg.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync(
            isActive ? "telegram.config.activated" : "telegram.config.deactivated", actorId, auditScope, ct).ConfigureAwait(false);
        return new TelegramConfigResult(TelegramConfigOutcome.Ok, cfg);
    }
}

public enum TelegramConfigOutcome
{
    Ok = 0,
    NotAuthorized = 1,
    UntrustedClock = 2,
    InvalidInput = 3,
    NotConfigured = 4,
}

public sealed record TelegramConfigResult(TelegramConfigOutcome Outcome, TelegramConfig? Config);
