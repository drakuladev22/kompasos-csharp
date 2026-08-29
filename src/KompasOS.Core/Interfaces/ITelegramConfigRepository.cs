using System;
using System.Threading;
using System.Threading.Tasks;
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
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<TelegramConfig?> GetAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Yeni sətri şifrələyib yazır. Köhnə sətir varsa <c>_history</c>-ə arxivlənir.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveReplacementAsync(
        Guid tenantId, TelegramReplacementIntent intent,
        Guid updatedBy, DateTimeOffset atUtc, CancellationToken ct = default);

    /// <summary>Sadə aktivlik dəyişikliyi — token toxunulmur.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SetActiveAsync(
        Guid tenantId, bool isActive, Guid updatedBy, DateTimeOffset atUtc, CancellationToken ct = default);
}
