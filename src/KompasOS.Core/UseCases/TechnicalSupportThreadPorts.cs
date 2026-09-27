using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// İşçinin ÖZ texniki dəstək yazışması — sağ-aşağı söhbət düyməsinin «Texniki dəstək» tərəfi.
///
/// <para>
/// <b>Niyə yazıldı (sahib, 2026-09-27):</b> «bir yerdən həm texniki dəstəyə, həm də
/// filiallar arası söhbətə bağlanmalıdır». İşçi tərəfdə texniki müraciət üçün HEÇ BİR ekran
/// yox idi: <see cref="SupportChatUseCase.SendAsync"/> yalnız diaqnostika ssenarisindən
/// çağırılırdı, hazırlayıcının (Telegram-dan gələn) cavabını isə işçi heç yerdə görə bilmirdi.
/// </para>
///
/// <para>
/// <b>Niyə yazma ilə eyni portda deyil:</b> <see cref="IBranchConversationSource"/> ilə eyni
/// səbəb — yazma <see cref="SupportChatUseCase"/>-dən keçir (icazə, sürət həddi, Telegram),
/// oxu isə hər poll tikində çağırılır və o asılılıqları daşımamalıdır. Oxu yalnız
/// <b>aktorun özünün açdığı</b> müraciətə baxır — başqasının yazışması bu portdan görünmür.
/// </para>
/// </summary>
public interface ITechnicalSupportThreadSource
{
    /// <summary>
    /// Aktorun ən son texniki müraciəti və mesajları — açıq olan üstündür, yoxdursa ən son
    /// bağlanmışı (işçi bağlanmış yazışmanın son cavabını da oxuya bilsin). Heç biri yoxdursa
    /// <c>null</c>.
    /// </summary>
    Task<MyTechnicalThread?> GetLatestAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default);

    /// <summary>
    /// Hazırlayıcının oxunmamış cavab sayı — düymənin nişanı üçün (mesajları yükləmədən, tək sorğu).
    /// </summary>
    Task<int> CountUnreadRepliesAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default);

    /// <summary>Hazırlayıcının cavablarını oxunmuş sayır (yalnız aktorun öz müraciəti).</summary>
    Task MarkRepliesReadAsync(TenantScope tenantScope, Guid ticketId, Guid employeeId, CancellationToken ct = default);
}

/// <param name="IsClosed">Müraciət bağlanıb — növbəti mesaj YENİ müraciət açır
/// (<see cref="SupportChatUseCase.SendAsync"/> qaydası).</param>
public sealed record MyTechnicalThread(
    Guid TicketId,
    string Subject,
    bool IsClosed,
    IReadOnlyList<MyTechnicalMessage> Messages);

public sealed record MyTechnicalMessage(
    Guid MessageId,
    string Body,
    DateTimeOffset CreatedAt,
    bool IsFromDeveloper);
