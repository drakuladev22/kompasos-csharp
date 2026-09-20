using System;
using System.Collections.Generic;
using System.Text;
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
///
/// <para>
/// <b>Arxivə aparan HƏR İKİ yol auditlənir</b> — həm söhbətin açılması
/// (<see cref="OpenAsync"/>), həm də siyahının özü (<see cref="ListAsync"/>). Yalnız birini
/// izləmək kifayət deyildi: siyahı mesaj gövdəsi üzrə axtarır və mövzu sütununda mesajın ilk
/// sözlərini göstərir, yəni «yalnız baxdım, açmadım» İZSİZ məzmun oxusu demək idi.
/// </para>
/// </summary>
public sealed class ChatArchiveUseCase
{
    /// <summary>
    /// Audit sətrinə düşən axtarış ifadəsinin maksimum uzunluğu (işarə sayı).
    ///
    /// <para>
    /// <b>Bu, «fallback» DEYİL — HƏDDİR</b> və qəsdən <c>system_limits</c>-ə çıxarılmayıb.
    /// Əsaslandırma <c>AttendanceApprovalUseCase.MinRejectReasonLength</c> ilə eynidir
    /// (CLAUDE.md §5, «Root parametri deyil» siyahısı): Root bu dəyəri 0-a endirə bilsəydi,
    /// audit sətri məhz özü üçün yazıldığı şeyi — axtarış ifadəsini — İTİRƏRDİ və arxiv
    /// yenidən izsiz daranan olardı. Yuxarıdan da bağlıdır: axtarış qutusuna bütöv mesaj
    /// gövdəsi yapışdırıla bilər, <c>audit_logs.action</c> isə <c>text</c>-dir (sxemdə uzunluq
    /// məhdudiyyəti yoxdur) — hədsiz uzun sətir audit ekranını praktik olaraq oxunmaz edərdi.
    /// </para>
    /// <para>
    /// 120 işarə seçilib, çünki real axtarış ifadəsi bir-iki sözdür; bu hədd normal
    /// istifadəni HEÇ VAXT kəsmir, yalnız sui-istifadəni məhdudlaşdırır.
    /// </para>
    /// </summary>
    public const int MaxAuditedSearchLength = 120;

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
    ///
    /// <para>
    /// <b>SİYAHI DA AUDİTLƏNİR — nə sınmışdı:</b> əvvəl yalnız <see cref="OpenAsync"/> iz
    /// qoyurdu, yəni sinif başlığındakı və 009 miqrasiyasındakı «arxivə baxmaq auditlənir»
    /// vədi yarımçıq idi. Siyahı «başlıqlar cədvəli» deyil — <see cref="ChatArchiveFilter.Search"/>
    /// sərbəst mətndir və Postgres adapteri onu mesaj GÖVDƏSİNƏ tətbiq edir
    /// (<c>m.body ILIKE '%' || @search || '%'</c>), <see cref="ArchivedConversation.Subject"/>
    /// isə mesajın İLK SƏKKİZ SÖZÜdür. Yəni operator tək bir söhbətə KLİKLƏMƏDƏN, ixtiyari
    /// söz yazıb hansı yazışmalarda onun keçdiyini və həmin yazışmaların ilk sətirlərini
    /// görə bilirdi — və jurnalda tək sətir də qalmırdı.
    /// </para>
    ///
    /// <para>
    /// <b>Nə yazılır:</b> süzgəcin məzmun-daraldıcıları — kanal, filial, tarix aralığı və
    /// axtarış İFADƏSİ. İfadə ən vacibidir: məhz o, mesaj gövdəsinə toxunur, ona görə
    /// «axtarış edildi» faktı tək başına kifayət etmir; jurnalı oxuyan adam NƏYİN
    /// axtarıldığını görməlidir.
    /// </para>
    ///
    /// <para>
    /// <b>Nəticə sayı QƏSDƏN yazılmır.</b> Yazsaydıq audit oxudan SONRAYA düşərdi (say ancaq
    /// oradan gəlir) və beləliklə «oxu baş verdi, amma iz hələ yoxdur» pəncərəsi açılardı —
    /// tam da qapamaq istədiyimiz pəncərə. Sıra <see cref="OpenAsync"/>-dəki ilə eynidir:
    /// əvvəl iz, sonra məzmun.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<ArchivedConversation>> ListAsync(
        Guid tenantId, Guid actorId, ChatArchiveFilter filter, CancellationToken ct = default)
    {
        if (filter is null) throw new ArgumentNullException(nameof(filter));

        var scope = TenantScope.Create(tenantId);
        await AssertPermittedAsync(scope, actorId, ct).ConfigureAwait(false);

        // Audit istisna UDMUR (CLAUDE.md §5): jurnal yazıla bilmirsə siyahı da qurulmur.
        await _audit.WriteAsync($"chat.archive.listed:{DescribeFilterForAudit(filter)}", actorId, scope, ct)
            .ConfigureAwait(false);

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

    /// <summary>
    /// Süzgəci BİR audit sətrinə çevirir — «kim, nə vaxt, NƏYİ daradı» sualının cavabı.
    ///
    /// <para>
    /// <b>Niyə sahə-dəyər mətni, JSON deyil:</b> qonşu naxış
    /// (<c>AuditQueryUseCase</c> → <c>AUDIT_LOG_VIEWED:{json}</c>) JSON yazır, lakin orada
    /// süzgəcin 8 sahəsi var və mətn onsuz da uzundur. Burada 5 sahə var və audit ekranı
    /// <c>action</c> sütununu TƏK SƏTİR kimi göstərir: qısa <c>a=b;c=d</c> forması eyni
    /// məlumatı dırnaq/qaçış səs-küyü olmadan oxunan saxlayır.
    /// </para>
    ///
    /// <para>
    /// <b>Axtarış ifadəsi SONUNCU sahədir — qəsdən:</b> ifadənin İÇİNDƏ <c>;</c> və ya
    /// <c>=</c> ola bilər; sonda olduqda belə işarələr yalnız ifadənin öz sərhədini
    /// bulandırır, ondan SONRAKI sahəni udmur (sonrakı sahə yoxdur).
    /// </para>
    ///
    /// <para>
    /// Boş sahə buraxılmır, <c>search=""</c> AÇIQ yazılır: sahənin yoxluğu ilə «ifadəsiz
    /// axtarış» eyni oxunsaydı, jurnalı oxuyan adam ifadənin ümumiyyətlə qeyd olunub-olunmadığını
    /// ayırd edə bilməzdi.
    /// </para>
    /// </summary>
    internal static string DescribeFilterForAudit(ChatArchiveFilter filter)
    {
        var parts = new List<string>(5);

        if (filter.Channel is SupportChannel channel) parts.Add($"channel={channel}");
        if (filter.StoreId is Guid storeId) parts.Add($"store={storeId}");

        // Tarix UTC-də və yalnız GÜN dəqiqliyində — süzgəc onsuz da gün sərhədi ilə işləyir,
        // saat/dəqiqə audit sətrini uzadıb heç nə əlavə etməzdi (CLAUDE.md §4: vaxt UTC-dir).
        if (filter.From is DateTimeOffset from) parts.Add($"from={from.UtcDateTime:yyyy-MM-dd}");
        if (filter.To is DateTimeOffset to) parts.Add($"to={to.UtcDateTime:yyyy-MM-dd}");

        // `Limit` QƏSDƏN yoxdur: o, nəyin axtarıldığını deyil, neçə sətir gətirildiyini
        // deyir və ekran onu heç vaxt dəyişmir (həmişə defolt). Hər sətirə sabit `limit=500`
        // yazmaq audit mətnini uzadıb heç bir sual cavablandırmazdı.
        parts.Add($"search={SanitizeSearchForAudit(filter.Search)}");

        return string.Join(";", parts);
    }

    /// <summary>
    /// Axtarış ifadəsini audit sətrinə uyğun hala salır: tək sətir + hədd + AÇIQ kəsmə nişanı.
    ///
    /// <para>
    /// <b>İdarəedici işarələr niyə boşluğa çevrilir:</b> istifadəçi axtarış qutusuna mesajdan
    /// kopyalanmış çoxsətirli mətn yapışdıra bilər. Sətir sonu <c>action</c> dəyərini iki
    /// sətrə bölərdi və audit ekranında ikinci hissə «başqa qeyd» kimi görünərdi. İşarələr
    /// SİLİNMİR, boşluqla əvəzlənir — silsəydik sözlər bir-birinə yapışıb ifadəni təhrif edərdi.
    /// </para>
    ///
    /// <para>
    /// <b>Kəsmə SÜKUTLA olmur:</b> hədd aşılanda sonda <c>+Nch</c> nişanı qalır. Sükutlu
    /// kəsmə auditi yalançı edərdi — oxuyan adam operatorun məhz həmin qısa ifadəni
    /// yazdığını sanardı.
    /// </para>
    /// </summary>
    private static string SanitizeSearchForAudit(string? raw)
    {
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text)) return "\"\"";

        var flattened = new StringBuilder(text.Length);
        foreach (var symbol in text) flattened.Append(char.IsControl(symbol) ? ' ' : symbol);
        var oneLine = flattened.ToString();

        if (oneLine.Length <= MaxAuditedSearchLength) return $"\"{oneLine}\"";

        var dropped = oneLine.Length - MaxAuditedSearchLength;
        return $"\"{oneLine[..MaxAuditedSearchLength]}\"+{dropped}ch";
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
