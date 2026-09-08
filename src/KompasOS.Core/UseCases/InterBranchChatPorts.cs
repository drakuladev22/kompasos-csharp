using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Support;

namespace KompasOS.Core.UseCases;

/// <summary>
/// Filiallar arası söhbət ekranının OXU tərəfi.
///
/// <para>
/// <b>Niyə yazma ilə eyni portda deyil:</b> yazma <see cref="SupportChatUseCase"/>-dən keçir,
/// çünki orada beş qapı və sürət-həddi var. Oxu isə qapısızdır (görünürlük RLS-dədir) və
/// ekran onu hər poll dövründə çağırır — ikisini bir portda birləşdirsəydik, oxu yolu da
/// use-case-in bütün asılılıqlarını daşımağa məcbur olardı.
/// </para>
/// </summary>
public interface IBranchConversationSource
{
    /// <summary>
    /// Bu filialın iştirak etdiyi danışıqlar — sol paneldəki siyahı.
    /// Ən son mesaja görə azalan sırada.
    /// </summary>
    Task<IReadOnlyList<BranchConversation>> ListForStoreAsync(
        TenantScope tenantScope, Guid storeId, CancellationToken ct = default);

    /// <summary>
    /// Bir danışığın mesajları. <c>is_deleted</c> olanlar BURAXILIR — sətir bazada qalır,
    /// yalnız adi söhbət görünüşündən gizlədilir (Root arxivi onları da göstərir).
    /// </summary>
    Task<IReadOnlyList<BranchChatMessage>> MessagesAsync(
        TenantScope tenantScope, Guid ticketId, CancellationToken ct = default);

    /// <summary>
    /// Qarşı tərəfin mesajlarını oxunmuş işarələyir.
    ///
    /// <para>
    /// <b>Yalnız QARŞI tərəfin mesajları:</b> öz göndərdiyini «oxumuş» saymaq sayğacı
    /// mənasız edərdi — göndərən onsuz da yazdığını bilir.
    /// </para>
    /// </summary>
    Task MarkReadAsync(
        TenantScope tenantScope, Guid ticketId, Guid readerStoreId, DateTimeOffset at,
        CancellationToken ct = default);
}

/// <summary>Sol paneldəki bir sətir.</summary>
/// <param name="OtherStoreId">Qarşı filial — bu ekranın sahibi olmayan tərəf.</param>
/// <param name="UnreadCount">Qarşı tərəfdən gələn və hələ oxunmamış mesajların sayı (badge).</param>
public sealed record BranchConversation(
    Guid TicketId,
    Guid OtherStoreId,
    string OtherStoreName,
    string Subject,
    SupportTicketStatus Status,
    DateTimeOffset LastMessageAt,
    int UnreadCount,
    bool IsUrgent);

/// <summary>
/// Söhbət balonu.
///
/// <para>
/// <b>Niyə <see cref="SupportMessage"/> deyil:</b> ekran göndərənin FİLİALINI və ADINI
/// göstərməlidir (qabarcıq rəngi və başlıq üçün), həmin sahələr isə domen record-unda
/// yoxdur və ora əlavə edilsəydi bütün digər istifadəçilər onları boş daşıyardı.
/// </para>
/// </summary>
public sealed record BranchChatMessage(
    Guid MessageId,
    Guid TicketId,
    string Body,
    DateTimeOffset CreatedAt,
    Guid? SenderId,
    Guid? SenderStoreId,
    string SenderName,
    string SenderStoreName,
    DateTimeOffset? ReadAt);
