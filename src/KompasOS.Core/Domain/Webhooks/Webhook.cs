using System;
using System.Net;
using System.Text.RegularExpressions;
using KompasOS.Core.Domain.Security;

namespace KompasOS.Core.Domain.Webhooks;

/// <summary>
/// SPEC v2 Faza 12.2 (Python `webhook_registry.py` köçürməsi) — Webhook uc-nöqtə aqreqatı.
/// <para>
/// <b>URL yoxlaması BURADADIR (yazı anında):</b> çatdırma qatı hələ yoxdur, sətir isə İNDİ yazılır —
/// yoxlamasız reyestr `http://169.254.169.254/...` kimi SSRF hədəfini sükutla qəbul edərdi.
/// Bu, çatdırma qatının OZ yoxlamasını ƏVƏZ ETMİR (CLAUDE.md §5: hər qayda İKİ yerdə) —
/// sətir DB-də dəyişdirilə bilər.
/// </para>
/// <para>
/// <b>Silmə YOX, deaktivasiya:</b> «bu hadisə keçmişdə hara göndərilirdi?» sualı cavabsız
/// qalmasın deyə <see cref="Deactivate"/> statusu dəyişir, sətri silmir.
/// </para>
/// <para>
/// <b>İmza açarı geri qaytarılmır (SEC-016):</b> <see cref="Secret"/> yalnız <see cref="SecretHandle"/>
/// — plain açar Infrastructure `webhook_endpoints.secret_encrypted`-də.
/// </para>
/// </summary>
public sealed class Webhook : AggregateRoot
{
    public const int MinEventTypeLength = 3;
    public const int MinSecretLength = 16;
    public const int MinTargetUrlLength = 8;
    /// <summary>
    /// Ad HTTP başlığına (`X-KompasOS-Event`) düşəcək — boşluq/nəzarət simvolu header injection yaradar.
    /// Nöqtə/alt-xətt saxlanılır: `FINE.PUBLISHED` kimi ad ağacları praktikada ən çox işlənir.
    /// </summary>
    private static readonly Regex EventTypePattern = new("^[A-Z0-9][A-Z0-9_.]*$", RegexOptions.Compiled);

    private Webhook(
        Guid id, Guid tenantId, string eventType, string targetUrl, SecretHandle secret,
        bool isActive, Guid createdBy, DateTimeOffset createdAtUtc)
    {
        Id = id;
        TenantId = tenantId;
        EventType = eventType;
        TargetUrl = targetUrl;
        Secret = secret;
        IsActive = isActive;
        CreatedBy = createdBy;
        CreatedAtUtc = createdAtUtc;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public string EventType { get; }
    public string TargetUrl { get; }
    public SecretHandle Secret { get; }
    public bool IsActive { get; private set; }
    public Guid CreatedBy { get; }
    public DateTimeOffset CreatedAtUtc { get; }

    public static Webhook Register(
        Guid id, Guid tenantId, string rawEventType, string rawUrl, string plainSecret,
        Guid createdBy, DateTimeOffset atUtc)
    {
        RequireUtc(atUtc, nameof(atUtc));
        var eventType = NormalizeEventType(rawEventType);
        var url = ValidateUrl(rawUrl);
        var secret = (plainSecret ?? string.Empty).Trim();
        if (secret.Length < MinSecretLength)
            throw new InvalidOperationException(
                $"İmza açarı minimum {MinSecretLength} simvol olmalıdır.");

        var handle = new SecretHandle(new string('•', 8) + secret[^Math.Min(4, secret.Length)..], atUtc);
        var webhook = new Webhook(id, tenantId, eventType, url, handle, isActive: true, createdBy, atUtc);
        webhook.RecordEvent(new WebhookRegisteredEvent(id, tenantId, eventType, url, createdBy, atUtc));
        return webhook;
    }

    public void Deactivate(Guid actorId, DateTimeOffset atUtc)
    {
        RequireUtc(atUtc, nameof(atUtc));
        if (!IsActive) return;
        IsActive = false;
        RecordEvent(new WebhookToggledEvent(Id, TenantId, IsActive: false, actorId, atUtc));
    }

    public void Activate(Guid actorId, DateTimeOffset atUtc)
    {
        RequireUtc(atUtc, nameof(atUtc));
        if (IsActive) return;
        IsActive = true;
        RecordEvent(new WebhookToggledEvent(Id, TenantId, IsActive: true, actorId, atUtc));
    }

    public static Webhook Hydrate(
        Guid id, Guid tenantId, string eventType, string targetUrl, SecretHandle secret,
        bool isActive, Guid createdBy, DateTimeOffset createdAtUtc)
        => new(id, tenantId, eventType, targetUrl, secret, isActive, createdBy, createdAtUtc);

    private static string NormalizeEventType(string raw)
    {
        var normalized = (raw ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length < MinEventTypeLength)
            throw new InvalidOperationException($"Hadisə tipi minimum {MinEventTypeLength} simvol olmalıdır.");
        if (!EventTypePattern.IsMatch(normalized))
            throw new InvalidOperationException(
                "Hadisə tipində yalnız BÖYÜK hərf, rəqəm, nöqtə və alt-xətt ola bilər.");
        return normalized;
    }

    private static string ValidateUrl(string raw)
    {
        var trimmed = (raw ?? string.Empty).Trim();
        if (trimmed.Length < MinTargetUrlLength)
            throw new InvalidOperationException("Hədəf URL çox qısadır.");
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            throw new InvalidOperationException("Hədəf URL düzgün formada deyil.");
        if (uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Webhook yalnız HTTPS qəbul edir.");
        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new InvalidOperationException("URL-də istifadəçi adı/parol olmamalıdır — imza açarından istifadə edin.");
        if (string.IsNullOrWhiteSpace(uri.Host))
            throw new InvalidOperationException("URL-də host yoxdur.");
        if (IsInternalHost(uri.Host))
            throw new InvalidOperationException(
                $"Daxili şəbəkə ünvanı qadağandır: {uri.Host} (SSRF qapısı).");
        return trimmed;
    }

    private static bool IsInternalHost(string host)
    {
        var lowered = host.ToLowerInvariant().TrimEnd('.');
        if (lowered == "localhost" || lowered == "localhost.localdomain" || lowered.EndsWith(".localhost"))
            return true;
        if (!IPAddress.TryParse(lowered.Trim('[', ']'), out var address))
            return false;
        // AD SƏVİYYƏSİNDƏ TAM YOXLAMA YOX (Python izahı):
        // `internal.corp` kimi ad daxili ünvana həll oluna bilər, amma DNS yazı yolunu şəbəkədən asılı edərdi.
        // Burada yalnız birmənalı hallar — qalanı çatdırma qatının işidir.
        var bytes = address.GetAddressBytes();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            // 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16, 169.254.0.0/16, 0.0.0.0, 224.0.0.0/4
            if (bytes[0] == 10) return true;
            if (bytes[0] == 172 && (bytes[1] & 0xF0) == 16) return true;
            if (bytes[0] == 192 && bytes[1] == 168) return true;
            if (bytes[0] == 169 && bytes[1] == 254) return true;
            if (bytes[0] == 0) return true;
            if (bytes[0] >= 224) return true;
        }
        else
        {
            // IPv6: unspecified (::), link-local (fe80::/10), unique-local (fc00::/7), multicast (ff00::/8)
            if (address.Equals(IPAddress.IPv6None) || address.Equals(IPAddress.IPv6Any)) return true;
            if (bytes[0] == 0xfe && (bytes[1] & 0xC0) == 0x80) return true;
            if ((bytes[0] & 0xFE) == 0xFC) return true;
            if (bytes[0] == 0xFF) return true;
        }
        return false;
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException($"«{field}» UTC olmalıdır.", field);
    }
}

public sealed record WebhookRegisteredEvent(
    Guid WebhookId, Guid TenantId, string EventType, string TargetUrl, Guid CreatedBy, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record WebhookToggledEvent(
    Guid WebhookId, Guid TenantId, bool IsActive, Guid ActorId, DateTimeOffset OccurredAt) : IDomainEvent;
