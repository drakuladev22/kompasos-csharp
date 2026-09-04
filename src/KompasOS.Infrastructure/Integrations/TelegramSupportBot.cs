using System;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Integrations;

/// <summary>
/// SPEC Faza 7 — Telegram Bot API (sadələşdirilmiş: HttpClient birbaşa Bot API endpoint-inə POST).
///
/// <para>
/// <b>Y-43 — MƏNBƏ DƏYİŞDİ.</b> Əvvəl token/chat/aktivlik <c>system_limits</c>-dən
/// <c>telegram_notifications_enabled</c>, <c>telegram_bot_token</c>, <c>telegram_chat_id</c>
/// açarları ilə oxunurdu. Canlı sxemdə Telegram konfiqurasiyası ORADA DEYİL —
/// <c>kompasos.telegram_config(tenant_id, bot_token_encrypted, chat_id, is_active, …)</c>
/// cədvəlindədir və token AES-256-GCM ilə şifrəlidir. Yəni bot şifrəsiz, boş bir mənbədən
/// oxuyurdu və HƏMİŞƏ səssizcə heç nə göndərmirdi. İndi mənbə
/// <see cref="ITelegramCredentialsSource"/>-dur (deşifrəni repository edir).
/// </para>
///
/// <para>
/// <b>Per-tenant:</b> konfiqurasiya <c>tenant_id</c> ilə açarlanır, ona görə aktiv sessiyanın
/// tenant-i (<see cref="IAmbientTenantContext"/>) lazımdır. Sessiya yoxdursa və ya Root
/// (cross-tenant) rejimdədirsə göndərmə BAŞ TUTMUR — mesaj səhv şirkətin chat-ına düşməkdənsə
/// göndərilməməlidir. Səbəb hər halda loglanır.
/// </para>
///
/// <para>
/// <b>Y-37/Y-41 — taymaut:</b> <c>HttpClient</c>-in defolt 100 saniyəsi burada tətbiq
/// OLUNMUR; hər sorğu <c>TELEGRAM_REQUEST_TIMEOUT_SECONDS</c>-dan gələn dəyərlə linked
/// <see cref="CancellationTokenSource"/> altında gedir. Klient paylaşılan ola bilər, ona görə
/// <c>HttpClient.Timeout</c>-a toxunulmur — o, bütün digər çağırışları da qısaldardı.
/// </para>
///
/// <para>
/// <b>SƏSSİZ UĞURSUZLUQ YOXDUR:</b> hər «göndərilmədi» halının konkret səbəbi jurnala düşür
/// (tenant yoxdur / sətir yoxdur / söndürülüb / natamam / deşifrə xətası / HTTP status).
/// Token isə HEÇ BİR yolda loglanmır — o, URL-in bir hissəsidir, ona görə URL də loglanmır.
/// </para>
/// </summary>
public sealed class TelegramSupportBot : ITelegramSupportBot
{
    /// <summary>
    /// <c>TELEGRAM_REQUEST_TIMEOUT_SECONDS</c> oxuna bilmədikdə (və ya ≤ 0 olduqda) istifadə
    /// olunan dəyər — <c>DefaultLimits</c>-dəki ilə eyni. Sıfır taymaut «dərhal ləğv» demək
    /// olardı, yəni Root paneldən sükutla söndürmə qapısı.
    /// </summary>
    public const double FallbackRequestTimeoutSeconds = 15;

    private readonly HttpClient _http;
    private readonly ITelegramCredentialsSource _credentials;
    private readonly IAmbientTenantContext _ambient;
    private readonly ISystemLimits _limits;
    private readonly ILogger<TelegramSupportBot> _log;

    public TelegramSupportBot(
        HttpClient http,
        ITelegramCredentialsSource credentials,
        IAmbientTenantContext ambient,
        ISystemLimits limits,
        ILogger<TelegramSupportBot> log)
    {
        _http = http;
        _credentials = credentials;
        _ambient = ambient;
        _limits = limits;
        _log = log;
    }

    public async Task<string?> SendAsync(string messageText, string storeName, string employeeName, string position, DateTimeOffset serverTime, CancellationToken cancellationToken = default)
    {
        var tenant = _ambient.Current;
        if (tenant is null)
        {
            _log.LogWarning("TELEGRAM_SEND_NO_TENANT — {Reason}", _ambient.UnavailableReasonAz);
            return null;
        }

        TelegramSendCredentials? config;
        try
        {
            config = await _credentials
                .GetSendCredentialsAsync(tenant.Scope, tenant.TenantId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogError("TELEGRAM_CONFIG_READ_FAILED tenant={Tenant} error={ExType}", tenant.TenantId, ex.GetType().Name);
            return null;
        }

        if (config is null)
        {
            _log.LogWarning(
                "TELEGRAM_SEND_SKIPPED tenant={Tenant} reason=not_configured — " +
                "«Telegram Bildirişləri» ekranından bot token və chat ID təyin edilməlidir.",
                tenant.TenantId);
            return null;
        }

        if (!config.IsActive)
        {
            // ƏVVƏLKİ QÜSUR: `if (!enabled) return null;` — heç bir iz qoymurdu, yəni
            // «inteqrasiya söndürülüb» ilə «inteqrasiya sınıb» halları eyni görünürdü.
            _log.LogInformation(
                "TELEGRAM_SEND_SKIPPED tenant={Tenant} reason=disabled — inteqrasiya Root paneldən söndürülüb.",
                tenant.TenantId);
            return null;
        }

        if (!config.IsComplete)
        {
            _log.LogWarning(
                "TELEGRAM_SEND_SKIPPED tenant={Tenant} reason=incomplete_config token_set={HasToken} chat_set={HasChat}",
                tenant.TenantId,
                !string.IsNullOrWhiteSpace(config.BotToken),
                !string.IsNullOrWhiteSpace(config.ChatId));
            return null;
        }

        var messageId = $"#msg_{DateTime.UtcNow:yyyyMMddHHmmss}{Random.Shared.Next(1000, 9999)}";
        // parse_mode=HTML üçün istifadəçi mətni escape olunmalıdır — əks halda `<`, `>`, `&` format-ı sındırır.
        static string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        var body = $"<b>{Esc(storeName)}</b> · {Esc(employeeName)} ({Esc(position)})\n<i>{serverTime:yyyy-MM-dd HH:mm} UTC</i>\n\n{Esc(messageText)}\n\n<code>{messageId}</code>";

        // Token URL path-in bir hissəsidir — çirklənmiş simvollar (whitespace, /) URL-i sındırır və
        // hostname-i dəyişdirməklə SSRF-ə qədər gedə bilər. Escape məcburidir.
        var safeToken = Uri.EscapeDataString(config.BotToken.Trim());
        var url = $"https://api.telegram.org/bot{safeToken}/sendMessage";

        var timeout = await ReadTimeoutAsync(tenant.Scope, cancellationToken).ConfigureAwait(false);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        try
        {
            using var response = await _http
                .PostAsJsonAsync(url, new { chat_id = config.ChatId, text = body, parse_mode = "HTML" }, cts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                // Cavab GÖVDƏSİ loglanmır (Telegram xətanı əks etdirərkən sorğunu da qaytara bilər).
                _log.LogWarning(
                    "TELEGRAM_SEND_FAILED tenant={Tenant} status={Status} — mesaj offline bufer-ə keçir.",
                    tenant.TenantId, (int)response.StatusCode);
                return null;
            }
            return messageId;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Çağıranın ləğvi «uğursuzluq» deyil — kooperativ dayanma yuxarı ötürülür.
            throw;
        }
        catch (OperationCanceledException)
        {
            _log.LogWarning(
                "TELEGRAM_SEND_TIMEOUT tenant={Tenant} timeout_seconds={Timeout} — mesaj offline bufer-ə keçir.",
                tenant.TenantId, timeout.TotalSeconds);
            return null;
        }
        catch (Exception ex)
        {
            // URL və ya token log-a düşməməlidir — yalnız tip və mesaj kontekstsiz.
            _log.LogWarning("TELEGRAM_SEND_FAILED tenant={Tenant} error={ExType} — mesaj offline bufer-ə keçir.",
                tenant.TenantId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// <c>TELEGRAM_REQUEST_TIMEOUT_SECONDS</c> — Y-41-də «ölü açar» kimi qeyd olunmuşdu:
    /// bazada var idi, heç kim oxumurdu. Sıfır/mənfi dəyər rədd edilir (bax
    /// <see cref="FallbackRequestTimeoutSeconds"/>) və səbəb loglanır.
    /// </summary>
    private async Task<TimeSpan> ReadTimeoutAsync(Core.Domain.Auth.TenantScope scope, CancellationToken ct)
    {
        double seconds;
        try
        {
            seconds = (double)await _limits
                .GetDecimalAsync(scope, SystemLimitKey.TelegramRequestTimeoutSeconds, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogWarning("TELEGRAM_TIMEOUT_LIMIT_UNREADABLE error={ExType} — {Fallback}s işlədilir.",
                ex.GetType().Name, FallbackRequestTimeoutSeconds);
            return TimeSpan.FromSeconds(FallbackRequestTimeoutSeconds);
        }

        if (seconds > 0) return TimeSpan.FromSeconds(seconds);

        _log.LogWarning(
            "TELEGRAM_TIMEOUT_LIMIT_INVALID value={Value} — {Fallback}s işlədilir.",
            seconds.ToString(CultureInfo.InvariantCulture), FallbackRequestTimeoutSeconds);
        return TimeSpan.FromSeconds(FallbackRequestTimeoutSeconds);
    }
}
