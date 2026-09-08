using System;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.Support;

/// <summary>
/// SPEC bölmə 8 — CHAT-1: bir ünvan, ÜÇ marşrut.
///
/// <para>
/// <b>Marşrut «kimə yazıram» sualının cavabıdır</b> və mövzu mətnindən DEYİL, ayrıca
/// sahədən oxunur: süzgəc, icazə qapısı və hesabat sərbəst mətnə söykənə bilməz.
/// </para>
/// </summary>
public enum SupportChannel
{
    /// <summary>İşçi → hazırlayıcı (Telegram-a çıxır).</summary>
    Technical = 0,

    /// <summary>İşçi → şirkətin öz CEO/Admin/HR-ı (Telegram-a çıxmır).</summary>
    Internal = 1,

    /// <summary>
    /// Filial → FİLİAL. Mağazalar bir-biri ilə birbaşa yazışır (məsələn mal ötürülməsi,
    /// növbə əvəzlənməsi, çatışmayan avadanlıq).
    ///
    /// <para>
    /// <b>Niyə ayrı kanal, adi «daxili müraciət» DEYİL:</b> daxili kanalın ünvanı
    /// şirkət mərkəzidir (CEO/Admin/HR) — orada hər filial yazışması mərkəzin qutusunu
    /// doldurardı və iki filialın öz aralarındakı sual görünməz olardı. Ayrı kanal həm
    /// ünvanı, həm də görünürlüyü dəqiqləşdirir.
    /// </para>
    ///
    /// <para>
    /// <b>Telegram-a ÇIXMIR:</b> bu, şirkətdaxili trafikdir; hazırlayıcının qrupuna
    /// düşməsi həm lazımsız, həm də məlumat sızmasıdır.
    /// </para>
    /// </summary>
    Branch = 2,
}

public static class SupportChannelExtensions
{
    /// <summary>Yalnız texniki kanal Telegram-a bildiriş verir.</summary>
    public static bool NotifiesTelegram(this SupportChannel c) => c == SupportChannel.Technical;

    public static string SectionTitleAz(this SupportChannel c) => c switch
    {
        SupportChannel.Technical => "Texniki Dəstək",
        SupportChannel.Internal => "Daxili Müraciətlər",
        SupportChannel.Branch => "Filiallar Arası",
        _ => c.ToString(),
    };

    /// <summary>
    /// Bu kanal HƏDƏF FİLİAL tələb edirmi. <c>true</c> olanda həm use-case, həm də DB
    /// CHECK-i (<c>chk_support_branch_target</c>) hədəfsiz sətri rədd edir.
    /// </summary>
    public static bool RequiresTargetStore(this SupportChannel c) => c == SupportChannel.Branch;
}

/// <summary>SPEC — support_tickets.status DB CHECK ilə eyni.</summary>
public enum SupportTicketStatus
{
    Open = 0,

    /// <summary>
    /// İşçidən əlavə məlumat gözlənilir. <b>DB qarşılığı <c>WAITING_CUSTOMER</c>-dır</b>,
    /// «WAITING» DEYİL — kod uzun müddət `'WAITING'` yazırdı və `ticket_status` enum-unda
    /// belə etiket olmadığı üçün HƏR status dəyişikliyi 22P02 ilə düşürdü.
    /// </summary>
    Waiting = 1,

    /// <summary>Cavablanıb, etiraz pəncərəsi işləyir.</summary>
    Resolved = 2,

    Closed = 3,

    /// <summary>
    /// Dəstək üzərində İŞLƏYİR. Sxemdə (<c>IN_PROGRESS</c>) əvvəldən vardı, domendə isə
    /// YOX idi — nəticədə bu statusda olan hər bilet oxunanda
    /// <c>NotSupportedException</c> atılırdı və söhbət ümumiyyətlə açılmırdı.
    /// </summary>
    InProgress = 4,
}

public static class SupportTicketStatusExtensions
{
    /// <summary>
    /// Ekranda görünən ad. <b>Enum-un öz adı istifadəçiyə göstərilmir</b> — «Open» və
    /// «WaitingCustomer» ingiliscədir, CLAUDE.md §4 isə bütün istifadəçi mətnlərinin
    /// Azərbaycanca olmasını tələb edir. Etiket BURADA, tərifin yanındadır ki, yeni status
    /// əlavə edən adam onu unutmasın.
    /// </summary>
    public static string LabelAz(this SupportTicketStatus s) => s switch
    {
        SupportTicketStatus.Open => "Açıq",
        SupportTicketStatus.InProgress => "İşdə",
        SupportTicketStatus.Waiting => "Məlumat gözlənilir",
        SupportTicketStatus.Resolved => "Həll olundu",
        SupportTicketStatus.Closed => "Bağlandı",
        _ => s.ToString(),
    };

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
    int UnreadFromStaff = 0,
    /// <summary>Danışığı başladan filial — <see cref="SupportChannel.Branch"/>-də məcburi.</summary>
    Guid? FromStoreId = null,
    /// <summary>Hədəf filial — YALNIZ <see cref="SupportChannel.Branch"/>-də dolu olur.</summary>
    Guid? ToStoreId = null)
{
    public bool IsOpen => Status.IsOpen();
    public SupportMessage? LastMessage => Messages.Count > 0 ? Messages[^1] : null;
}
