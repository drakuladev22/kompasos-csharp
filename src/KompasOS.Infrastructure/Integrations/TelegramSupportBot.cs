using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Integrations;

/// <summary>
/// SPEC Faza 7 — Telegram Bot API (sadələşdirilmiş: HttpClient birbaşa Bot API endpoint-inə POST).
/// Token+ChatId ROOT panelindən (system_limits) alınır. Uğursuz halda offline-bufer-ə düşür (log).
/// </summary>
public sealed class TelegramSupportBot : ITelegramSupportBot
{
    private readonly HttpClient _http;
    private readonly IRootControlService _root;
    private readonly ILogger<TelegramSupportBot> _log;

    public TelegramSupportBot(HttpClient http, IRootControlService root, ILogger<TelegramSupportBot> log)
    {
        _http = http;
        _root = root;
        _log = log;
    }

    public async Task<string?> SendAsync(string messageText, string storeName, string employeeName, string position, DateTimeOffset serverTime, CancellationToken cancellationToken = default)
    {
        var enabled = string.Equals(await _root.GetAsync(TenantScope.Root, "telegram_notifications_enabled", cancellationToken).ConfigureAwait(false), "true", StringComparison.OrdinalIgnoreCase);
        if (!enabled) return null;
        var token = await _root.GetAsync(TenantScope.Root, "telegram_bot_token", cancellationToken).ConfigureAwait(false);
        var chatId = await _root.GetAsync(TenantScope.Root, "telegram_chat_id", cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(chatId))
        {
            _log.LogWarning("Telegram config natamamdır — mesaj göndərilmədi.");
            return null;
        }

        var messageId = $"#msg_{DateTime.UtcNow:yyyyMMddHHmmss}{Random.Shared.Next(1000, 9999)}";
        // parse_mode=HTML üçün istifadəçi mətni escape olunmalıdır — əks halda `<`, `>`, `&` format-ı sındırır.
        static string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        var body = $"<b>{Esc(storeName)}</b> · {Esc(employeeName)} ({Esc(position)})\n<i>{serverTime:yyyy-MM-dd HH:mm} UTC</i>\n\n{Esc(messageText)}\n\n<code>{messageId}</code>";

        // Token URL path-in bir hissəsidir — çirklənmiş simvollar (whitespace, /) URL-i sındırır və
        // hostname-i dəyişdirməklə SSRF-ə qədər gedə bilər. Escape məcburidir.
        var safeToken = Uri.EscapeDataString(token.Trim());
        var url = $"https://api.telegram.org/bot{safeToken}/sendMessage";
        try
        {
            var response = await _http.PostAsJsonAsync(url, new { chat_id = chatId, text = body, parse_mode = "HTML" }, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            return messageId;
        }
        catch (Exception ex)
        {
            // URL və ya token log-a düşməməlidir — yalnız tip və mesaj kontekstsiz.
            _log.LogWarning("Telegram mesaj göndərilmədi (offline bufer-ə keçir): {ExType}", ex.GetType().Name);
            return null;
        }
    }
}
