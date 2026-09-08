using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SÖHBƏT ARXİVİ — bütün keçmiş yazışmalar, hər üç kanal üzrə.
///
/// <para>
/// <b>Niyə ayrıca use-case, mövcud inbox-a süzgəc ƏLAVƏ ETMƏK deyil:</b> inbox gündəlik
/// iş alətidir və onun görünürlük qaydaları var (filial C, A↔B söhbətini görmür; daxili
/// müraciət ayrıca flag tələb edir). Arxiv isə həmin qaydalardan KƏNARA çıxır. İki fərqli
/// görünürlük rejimini bir ekranda birləşdirsəydik, süzgəc parametrinin bir dəyəri
/// sükutla bütün məhdudiyyətləri açardı — və bu, ən təhlükəli qüsur növüdür.
/// </para>
///
/// <para>
/// <b>Silinmə YOXDUR:</b> arxiv <c>is_deleted</c> işarəli mesajları DA göstərir. Soft-delete
/// yalnız gündəlik görünüşü təmizləyir; sətir, vaxt möhürü və müəllif yerində qalır.
/// </para>
/// </summary>
public sealed class ChatArchiveUseCase
{
    private readonly IChatArchiveSource _archive;
    private readonly IPermissionService _permissions;
    private readonly IAuditLog _audit;

    public ChatArchiveUseCase(
        IChatArchiveSource archive,
        IPermissionService permissions,
        IAuditLog audit)
    {
        _archive = archive ?? throw new ArgumentNullException(nameof(archive));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
    }

    /// <summary>
    /// Arxiv siyahısı. İcazə YOXDURSA boş siyahı DEYİL, istisna atılır — sükutlu boş
    /// nəticə operatoru «arxivdə heç nə yoxdur» qənaətinə gətirərdi.
    /// </summary>
    public async Task<IReadOnlyList<ArchivedConversation>> ListAsync(
        Guid tenantId, Guid actorId, ChatArchiveFilter filter, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await AssertPermittedAsync(scope, actorId, ct).ConfigureAwait(false);
        return await _archive.ListAsync(scope, filter, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Bir söhbətin TAM tarixçəsi — silinmiş mesajlar da daxil.
    ///
    /// <para>
    /// <b>BAXIŞ AUDİTLƏNİR.</b> Bu, «şəffaflıq üçün» tələbidir: arxiv istənilən işçinin
    /// istənilən yazışmasını açır, ona görə arxivə kimin nə vaxt baxdığı da qeyd olunmalıdır.
    /// Audit yazısı istisna UDMUR (CLAUDE.md §5) — jurnal yazıla bilmirsə məzmun da
    /// göstərilmir, çünki izsiz baxış məhz qaçınmaq istədiyimiz haldır.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<ArchivedMessage>> OpenAsync(
        Guid tenantId, Guid actorId, Guid ticketId, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await AssertPermittedAsync(scope, actorId, ct).ConfigureAwait(false);

        // Sıra QƏSDƏN belədir: əvvəl iz, sonra məzmun.
        await _audit.WriteAsync($"chat.archive.viewed:{ticketId}", actorId, scope, ct).ConfigureAwait(false);

        return await _archive.MessagesAsync(scope, ticketId, ct).ConfigureAwait(false);
    }

    private async Task AssertPermittedAsync(TenantScope scope, Guid actorId, CancellationToken ct)
    {
        var ok = await _permissions
            .HasPermissionAsync(scope, actorId, PermissionCatalog.DbKey(Permission.CanViewChatArchive), ct)
            .ConfigureAwait(false);
        if (ok) return;

        await _audit.WriteAsync("chat.archive.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException("Söhbət arxivinə baxış icazəniz yoxdur.");
    }
}

/// <summary>
/// Arxiv süzgəci. Bütün sahələr istəyə bağlıdır — <c>null</c> = daraltma yoxdur.
///
/// <para>
/// <b><c>IncludeDeleted</c> QƏSDƏN YOXDUR.</b> Əvvəl belə bir sahə elan olunmuşdu, lakin heç
/// bir sorğu ona baxmırdı — yəni «tənzimləmə var, təsiri yoxdur» halı. Arxiv silinmiş
/// mesajları HƏMİŞƏ göstərir; onun bütün mənası budur. Süzgəc kimi saxlasaydıq, çağıran
/// <c>false</c> ötürüb «silinmişlər gizləndi» sanardı, praktikada isə heç nə dəyişməzdi.
/// </para>
/// </summary>
public sealed record ChatArchiveFilter(
    SupportChannel? Channel = null,
    Guid? StoreId = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    string? Search = null,
    int Limit = 500);

/// <summary>Arxiv siyahısının bir sətri.</summary>
public sealed record ArchivedConversation(
    Guid TicketId,
    SupportChannel Channel,
    string Subject,
    SupportTicketStatus Status,
    string StoreName,
    string CounterpartName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastMessageAt,
    int MessageCount,
    int DeletedMessageCount);

/// <summary>Arxivdəki bir mesaj — silinmişlər də daxil.</summary>
public sealed record ArchivedMessage(
    Guid MessageId,
    string Body,
    DateTimeOffset CreatedAt,
    string SenderName,
    string SenderStoreName,
    bool IsFromDeveloper,
    bool FromTelegram,
    bool IsDeleted);

/// <summary>
/// Arxivin oxu tərəfi. YALNIZ oxu — arxiv heç nə dəyişmir, ona görə portda yazma metodu
/// yoxdur və bu, struktur zəmanətdir: «arxivə baxış məlumatı dəyişə bilməz».
/// </summary>
public interface IChatArchiveSource
{
    Task<IReadOnlyList<ArchivedConversation>> ListAsync(
        TenantScope tenantScope, ChatArchiveFilter filter, CancellationToken ct = default);

    Task<IReadOnlyList<ArchivedMessage>> MessagesAsync(
        TenantScope tenantScope, Guid ticketId, CancellationToken ct = default);
}
