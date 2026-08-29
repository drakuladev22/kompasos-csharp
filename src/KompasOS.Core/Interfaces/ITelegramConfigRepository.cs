using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Notifications;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC CHAT-1 Faza 3 — `telegram_config` + `telegram_config_history` port.
/// <para>
/// <b>Şifrələmə bu portun arxasındadır:</b> use case açıq mətnli tokenlə işləyir
/// (<see cref="TelegramReplacementIntent"/>), implementasiya isə AES-256-GCM ilə şifrələyib
/// <c>secret_encrypted</c> sütununa yazır. Domain plain-text görməz.
/// </para>
/// </summary>
public interface ITelegramConfigRepository
{
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<TelegramConfig?> GetAsync(Guid tenantId, CancellationToken ct = default);

    Task<TelegramConfig?> GetAsync(TenantScope tenantScope, Guid tenantId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetAsync(tenantId, ct);
#pragma warning restore CS0618
    }

    /// <summary>Yeni sətri şifrələyib yazır. Köhnə sətir varsa <c>_history</c>-ə arxivlənir.</summary>
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task SaveReplacementAsync(
        Guid tenantId, TelegramReplacementIntent intent,
        Guid updatedBy, DateTimeOffset atUtc, CancellationToken ct = default);

    Task SaveReplacementAsync(
        TenantScope tenantScope, Guid tenantId, TelegramReplacementIntent intent,
        Guid updatedBy, DateTimeOffset atUtc, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveReplacementAsync(tenantId, intent, updatedBy, atUtc, ct);
#pragma warning restore CS0618
    }

    /// <summary>Sadə aktivlik dəyişikliyi — token toxunulmur.</summary>
    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task SetActiveAsync(
        Guid tenantId, bool isActive, Guid updatedBy, DateTimeOffset atUtc, CancellationToken ct = default);

    Task SetActiveAsync(
        TenantScope tenantScope, Guid tenantId, bool isActive, Guid updatedBy, DateTimeOffset atUtc, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SetActiveAsync(tenantId, isActive, updatedBy, atUtc, ct);
#pragma warning restore CS0618
    }
}
