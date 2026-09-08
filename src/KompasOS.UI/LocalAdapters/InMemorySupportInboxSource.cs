using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Developer;
using KompasOS.Core.Domain.Support;

namespace KompasOS.UI.LocalAdapters;

/// <summary>
/// Admin/HR-in inbox-u üçün oxu tərəfi. Core-da <c>SupportChatUseCase</c> yalnız İŞÇİ tərəfini
/// (send / status dəyişikliyi) ehtiva edir — həqiqi «bütün tenant müraciətlərini gətir»
/// portu hələ Core-a əlavə edilməyib.
/// <para>
/// Bu UI-tərəf adapter (SUPPORT-INBOX-LIST portu) həmin boşluğu vaxtı gələnədək doldurur.
/// Data agent Core-a həqiqi <c>ISupportInboxReader</c> əlavə etdikdən sonra bu sinif silinir
/// və VM birbaşa Core portunu enjekt edir.
/// </para>
/// </summary>
public interface ISupportInboxSource
{
    /// <param name="search">
    /// Mövzu VƏ mesaj mətni üzrə axtarış. Yalnız mövzuda axtarsaydıq, operator «hansı
    /// müraciətdə həmin xətadan danışılırdı?» sualına cavab tapa bilməzdi — mövzu adətən
    /// mesajın ilk səkkiz sözüdür, problemin təfərrüatı isə gövdədədir.
    /// </param>
    /// <param name="from">Yaranma tarixinin aşağı həddi (daxil).</param>
    /// <param name="to">Yaranma tarixinin yuxarı həddi (həmin GÜNÜN sonuna qədər).</param>
    Task<IReadOnlyList<TicketRecord>> ListAsync(
        Guid tenantId, SupportChannel? channel, SupportTicketStatus? status,
        string? search = null, DateTimeOffset? from = null, DateTimeOffset? to = null,
        Guid? storeId = null, CancellationToken ct = default);
    Task<IReadOnlyList<SupportMessage>> MessagesAsync(Guid ticketId, CancellationToken ct = default);
    Task AppendReplyAsync(Guid ticketId, Guid actorId, string body, CancellationToken ct = default);
}

public sealed class InMemorySupportInboxSource : ISupportInboxSource
{
    private readonly List<(TicketRecord Ticket, SupportChannel Channel, List<SupportMessage> Messages)> _tickets = Seed();

    public Task<IReadOnlyList<TicketRecord>> ListAsync(
        Guid tenantId, SupportChannel? channel, SupportTicketStatus? status,
        string? search = null, DateTimeOffset? from = null, DateTimeOffset? to = null,
        Guid? storeId = null, CancellationToken ct = default)
    {
        IEnumerable<(TicketRecord Ticket, SupportChannel Channel, List<SupportMessage> Messages)> q = _tickets;
        if (channel is SupportChannel ch)
            q = q.Where(t => t.Channel == ch);
        if (status is SupportTicketStatus st)
        {
            var label = st.ToString();
            q = q.Where(t => string.Equals(t.Ticket.Status, label, StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var needle = search.Trim();
            q = q.Where(t =>
                t.Ticket.Subject.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || t.Messages.Any(m => m.Body.Contains(needle, StringComparison.OrdinalIgnoreCase)));
        }
        if (storeId is Guid store) q = q.Where(t => t.Ticket.StoreId == store);
        if (from is DateTimeOffset f) q = q.Where(t => t.Ticket.CreatedAt >= f);
        if (to is DateTimeOffset t2) q = q.Where(t => t.Ticket.CreatedAt <= t2);
        return Task.FromResult<IReadOnlyList<TicketRecord>>(q.Select(t => t.Ticket).ToList());
    }

    public Task<IReadOnlyList<SupportMessage>> MessagesAsync(Guid ticketId, CancellationToken ct = default)
    {
        var found = _tickets.FirstOrDefault(t => t.Ticket.TicketId == ticketId.ToString());
        return Task.FromResult<IReadOnlyList<SupportMessage>>(found.Messages?.ToList() ?? new List<SupportMessage>());
    }

    public Task AppendReplyAsync(Guid ticketId, Guid actorId, string body, CancellationToken ct = default)
    {
        var found = _tickets.FirstOrDefault(t => t.Ticket.TicketId == ticketId.ToString());
        found.Messages?.Add(new SupportMessage(
            Guid.NewGuid(), ticketId, body, DateTimeOffset.UtcNow, IsFromDeveloper: true, SenderId: actorId));
        return Task.CompletedTask;
    }

    private static List<(TicketRecord, SupportChannel, List<SupportMessage>)> Seed()
    {
        var now = DateTimeOffset.UtcNow;
        var list = new List<(TicketRecord, SupportChannel, List<SupportMessage>)>();
        var id1 = Guid.NewGuid();
        list.Add((
            new TicketRecord(id1.ToString(), "Bakı-01", "Kamera saatı yanlış",
                Status: "Open", CreatedAt: now.AddHours(-6), FirstResponseAt: null, ClosedAt: null,
                MessageCount: 2, LastMessageAt: now.AddHours(-1)),
            SupportChannel.Technical,
            new List<SupportMessage>
            {
                new(Guid.NewGuid(), id1, "Kamera vaxtı 10 dəqiqə geri qalır.", now.AddHours(-6), false),
                new(Guid.NewGuid(), id1, "Ekstra: dünəndən başlayıb.", now.AddHours(-1), false),
            }));
        var id2 = Guid.NewGuid();
        list.Add((
            new TicketRecord(id2.ToString(), "Sumqayıt-02", "Növbə cədvəli haqqında",
                Status: "Waiting", CreatedAt: now.AddDays(-1), FirstResponseAt: now.AddHours(-20), ClosedAt: null,
                MessageCount: 3, LastMessageAt: now.AddHours(-4)),
            SupportChannel.Internal,
            new List<SupportMessage>
            {
                new(Guid.NewGuid(), id2, "Növbələrimin dəyişməsini xahiş edirəm.", now.AddDays(-1), false),
                new(Guid.NewGuid(), id2, "Səbəbi izah edin lütfən.", now.AddHours(-20), true),
                new(Guid.NewGuid(), id2, "Ailə vəziyyəti.", now.AddHours(-4), false),
            }));
        return list;
    }
}
