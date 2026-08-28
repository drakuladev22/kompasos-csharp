using System;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.Support;

/// <summary>SPEC bölmə 8 — CHAT-1: bir ünvan, iki kanal (texniki / daxili).</summary>
public enum SupportChannel
{
    /// <summary>İşçi → hazırlayıcı (Telegram-a çıxır).</summary>
    Technical = 0,
    /// <summary>İşçi → şirkətin öz CEO/Admin/HR-ı (Telegram-a çıxmır).</summary>
    Internal = 1,
}

public static class SupportChannelExtensions
{
    /// <summary>Yalnız texniki kanal Telegram-a bildiriş verir.</summary>
    public static bool NotifiesTelegram(this SupportChannel c) => c == SupportChannel.Technical;

    public static string SectionTitleAz(this SupportChannel c) => c switch
    {
        SupportChannel.Technical => "Texniki Dəstək",
        SupportChannel.Internal => "Daxili Müraciətlər",
        _ => c.ToString(),
    };
}

/// <summary>SPEC — support_tickets.status DB CHECK ilə eyni.</summary>
public enum SupportTicketStatus
{
    Open = 0,
    /// <summary>İşçidən əlavə məlumat gözlənilir.</summary>
    Waiting = 1,
    /// <summary>Cavablanıb, etiraz pəncərəsi işləyir.</summary>
    Resolved = 2,
    Closed = 3,
}

public static class SupportTicketStatusExtensions
{
    /// <summary>«Cavab yazıla bilərmi» — Resolved da açıq sayılır (etiraz pəncərəsi).</summary>
    public static bool IsOpen(this SupportTicketStatus s) => s != SupportTicketStatus.Closed;

    /// <summary>Naviqasiyadakı sayğac YALNIZ Open statusu sayır (tg1.md Faza 6).</summary>
    public static bool CountsTowardBadge(this SupportTicketStatus s) => s == SupportTicketStatus.Open;

    public static void AssertTransitionAllowed(this SupportTicketStatus current, SupportTicketStatus next)
    {
        // Sadə qapı: Closed → yalnız Open (yenidən aç). Digər halları use case audit-ləyir.
        if (current == SupportTicketStatus.Closed && next != SupportTicketStatus.Open)
            throw new InvalidOperationException(
                $"Bağlı müraciət yalnız Open statusuna qaytarıla bilər ({current} → {next}).");
    }
}

/// <summary>
/// Bir chat balonu. IsFromDeveloper adı sxem-in <c>support_messages</c> sütunundan gəlir:
/// cavablayan tərəfi bildirir — texniki kanalda hazırlayıcı, daxili kanalda CEO/Admin/HR.
/// </summary>
public sealed record SupportMessage(
    Guid MessageId,
    Guid TicketId,
    string Body,
    DateTimeOffset CreatedAt,
    bool IsFromDeveloper,
    Guid? SenderId = null,
    string? TelegramRef = null,
    DateTimeOffset? TelegramSentAt = null,
    bool FromTelegram = false);

/// <summary>Bir müraciət + onun bütün mesajları.</summary>
public sealed record SupportThread(
    Guid TicketId,
    string Subject,
    SupportTicketStatus Status,
    DateTimeOffset CreatedAt,
    IReadOnlyList<SupportMessage> Messages,
    SupportChannel Channel = SupportChannel.Technical,
    Guid? OpenedBy = null,
    bool IsUrgent = false,
    int UnreadFromDeveloper = 0,
    int UnreadFromStaff = 0)
{
    public bool IsOpen => Status.IsOpen();
    public SupportMessage? LastMessage => Messages.Count > 0 ? Messages[^1] : null;
}
