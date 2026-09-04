using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Infrastructure.Integrations;

/// <summary>
/// Y-43 — Telegram şlüzünün göndərmə üçün ehtiyac duyduğu AÇIQ MƏTNLİ kredensiallar.
///
/// <para>
/// <b>Niyə Core-da DEYİL, məhz Infrastructure-da:</b> <see cref="Core.Interfaces.ITelegramConfigRepository"/>
/// domenə YALNIZ <c>SecretHandle</c> (maska) verir — bu, SEC-016-nın qəsdən qoyduğu sərhəddir və
/// pozulmamalıdır. Lakin botun Bot API-yə çağırış edə bilməsi üçün token-in deşifrə olunmuş
/// forması bir yerdə lazımdır. Həmin «bir yer» şifrələməni onsuz da bilən qatdır: repository.
/// Bu port beləliklə plain token-i Domain/UI-a heç vaxt çıxarmadan yalnız şlüzə verir.
/// </para>
///
/// <para>
/// <b>Per-tenant:</b> <c>kompasos.telegram_config</c>-in PK-si <c>tenant_id</c>-dir. Şirkətlərin
/// bot-ları FƏRQLİDİR — <c>TenantScope.Root</c> ilə oxumaq bir şirkətin mesajını başqasının
/// chat-ına göndərə bilərdi, ona görə scope məcburidir və Root fail-closed rədd edilir.
/// </para>
/// </summary>
public interface ITelegramCredentialsSource
{
    /// <summary>
    /// Tenant-in bot kredensialları. Sətir yoxdursa <c>null</c> (səbəb çağıranda loglanır).
    /// </summary>
    Task<TelegramSendCredentials?> GetSendCredentialsAsync(
        TenantScope tenantScope, Guid tenantId, CancellationToken ct = default);
}

/// <summary>
/// Deşifrə olunmuş göndərmə kredensialları. <b>LOG-A YAZILMIR</b> — <see cref="ToString"/>
/// qəsdən override olunub ki, record-un standart printeri token-i jurnala tökməsin
/// (`_log.LogX("... {Creds}", creds)` səhvi susdurulmuş sızma olardı).
/// </summary>
public sealed record TelegramSendCredentials(string BotToken, string ChatId, bool IsActive)
{
    public bool IsComplete => !string.IsNullOrWhiteSpace(BotToken) && !string.IsNullOrWhiteSpace(ChatId);

    public override string ToString() =>
        $"TelegramSendCredentials {{ BotToken = <gizli>, ChatId = {ChatId}, IsActive = {IsActive} }}";
}
