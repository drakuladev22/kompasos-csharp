using System;
using KompasOS.Core.Domain.Security;

namespace KompasOS.Core.Domain.Notifications;

/// <summary>
/// SPEC CHAT-1 Faza 3 — «Telegram Bildirişləri» konfiqurasiya aqreqatı.
/// <para>
/// <b>Sirr aqreqatda AÇIQ saxlanmır (SEC-016):</b> plain-text token yalnız Infrastructure
/// tərəfindəki `TelegramSettings` DTO-suna çıxır (şlüzün oxuduğu forma), Domain isə yalnız
/// <see cref="SecretHandle"/> saxlayır. Token dəyişdirildikdə köhnə sətir SİLİNMİR —
/// arxivləmə Repository işidir; domen sadəcə «yenilənmiş» faktını hadisə ilə elan edir.
/// </para>
/// </summary>
public sealed class TelegramConfig : AggregateRoot
{
    /// <summary>
    /// Bot token minimal uzunluğu. FORMAT QAYDASI DEYİL — SƏHV-YAPIŞDIRMA QAPISI:
    /// Telegram token-i heç vaxt 40 simvoldan qısa deyil.
    /// </summary>
    public const int MinTokenLength = 40;

    /// <summary>Maskada göstərilən son simvol sayı — Root tanıya bilməlidir, oxuya bilməməlidir.</summary>
    public const int TokenVisibleSuffix = 4;

    private TelegramConfig(
        Guid tenantId, SecretHandle token, string chatId, bool isActive,
        Guid? updatedBy, DateTimeOffset? updatedAtUtc)
    {
        TenantId = tenantId;
        Token = token;
        ChatId = chatId;
        IsActive = isActive;
        UpdatedBy = updatedBy;
        UpdatedAtUtc = updatedAtUtc;
    }

    public Guid TenantId { get; }
    public SecretHandle Token { get; private set; }
    public string ChatId { get; private set; }
    public bool IsActive { get; private set; }
    public Guid? UpdatedBy { get; private set; }
    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public bool IsConfigured => Token.IsConfigured && !string.IsNullOrWhiteSpace(ChatId);

    /// <summary>
    /// Repository-nin sətri yenidən qurması üçün. Sirrin plain-text-i domenə HEÇ VAXT
    /// düşmür — repository sadəcə handle qurur.
    /// </summary>
    public static TelegramConfig Hydrate(
        Guid tenantId, SecretHandle token, string chatId, bool isActive,
        Guid? updatedBy, DateTimeOffset? updatedAtUtc)
        => new(tenantId, token, chatId ?? string.Empty, isActive, updatedBy, updatedAtUtc);

    /// <summary>İlk dəfə qurulmamış tenant üçün boş aqreqat — ekran forma kimi açılır.</summary>
    public static TelegramConfig Empty(Guid tenantId)
        => new(tenantId, SecretHandle.None, string.Empty, isActive: false, null, null);

    /// <summary>Yeni token/chat ID təyin edir. <paramref name="isActive"/> `null` = «vəziyyətə toxunma».</summary>
    public TelegramReplacementIntent Replace(
        string plainToken, string chatId, bool? isActive, Guid updatedBy, DateTimeOffset atUtc)
    {
        RequireUtc(atUtc, nameof(atUtc));
        var trimmedToken = (plainToken ?? string.Empty).Trim();
        var trimmedChat = (chatId ?? string.Empty).Trim();
        if (trimmedToken.Length < MinTokenLength)
            throw new InvalidOperationException(
                $"Bot token minimum {MinTokenLength} simvol olmalıdır.");
        if (trimmedChat.Length == 0)
            throw new InvalidOperationException("Chat ID boş ola bilməz.");

        // İSTİFADƏÇİ VƏZİYYƏTİ QORUNUR (Python izahı): əvvəl defolt `true` idi və
        // Root inteqrasiyanı QƏSDƏN söndürdükdə, botu dəyişəndə özü-özünə yenidən
        // aktivləşirdi. `null` isə ilk konfiqurasiyada `true` seçilir.
        var effective = isActive ?? (UpdatedAtUtc is null ? true : IsActive);

        var wasConfigured = IsConfigured;
        var mask = Mask(trimmedToken);
        Token = new SecretHandle(mask, atUtc);
        ChatId = trimmedChat;
        IsActive = effective;
        UpdatedBy = updatedBy;
        UpdatedAtUtc = atUtc;

        RecordEvent(new TelegramConfigReplacedEvent(TenantId, updatedBy, mask, effective, wasConfigured, atUtc));
        return new TelegramReplacementIntent(trimmedToken, trimmedChat, effective, mask, wasConfigured);
    }

    public void SetActive(bool isActive, Guid updatedBy, DateTimeOffset atUtc)
    {
        RequireUtc(atUtc, nameof(atUtc));
        // Token TOXUNULMUR — Root botu müvəqqəti söndürüb yenidən qoşa bilməlidir.
        IsActive = isActive;
        UpdatedBy = updatedBy;
        UpdatedAtUtc = atUtc;
        RecordEvent(new TelegramConfigActivatedEvent(TenantId, updatedBy, isActive, atUtc));
    }

    /// <summary>`1234567890:AAG...xyz9` → `••••••••xyz9`. Boş token boş qalır.</summary>
    public static string Mask(string plainToken)
    {
        var cleaned = (plainToken ?? string.Empty).Trim();
        if (cleaned.Length == 0) return string.Empty;
        var suffix = cleaned.Length <= TokenVisibleSuffix
            ? cleaned
            : cleaned[^TokenVisibleSuffix..];
        return new string('•', 8) + suffix;
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException($"«{field}» UTC olmalıdır.", field);
    }
}

/// <summary>
/// Aqreqat sirrin plain-text formasını SAXLAMIR, lakin repository-ə şifrələmək üçün TƏK dəfə
/// ötürməlidir. Bu record use-case-dən repository-ə pəncərə — sonra dərhal atılır.
/// </summary>
public sealed record TelegramReplacementIntent(
    string PlainToken,
    string ChatId,
    bool IsActive,
    string TokenMask,
    bool ReplacedExisting);

public sealed record TelegramConfigReplacedEvent(
    Guid TenantId, Guid UpdatedBy, string TokenMask, bool IsActive,
    bool ReplacedExisting, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record TelegramConfigActivatedEvent(
    Guid TenantId, Guid UpdatedBy, bool IsActive, DateTimeOffset OccurredAt) : IDomainEvent;
