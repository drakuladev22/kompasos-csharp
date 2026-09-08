using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 8 + CHAT-1 — tenant tərəfindəki dəstək widget-i (İŞÇİ ucu).
/// <para>
/// PIN-lockout naxışı (SEC-01) + Faza 12.1 sürət-həddi: rate-limit qapısı GÖNDƏRMƏDƏN
/// ƏVVƏL yoxlanır — qiflənmiş istifadəçinin mesajı NƏ ticket açır, NƏ də sayğacı artırır.
/// </para>
/// <para>
/// Mesaj matni AUDİT-LƏNMİR (support_messages onsuz da append-only iz saxlayır);
/// söhbətin STATUS dəyişikliyi isə audit-lənir (Reply/Set-status use case ekstensiyasında).
/// </para>
/// </summary>
public sealed class SupportChatUseCase
{
    public const int MinBodyLength = 2;
    public const int MaxBodyLength = 4000;
    public const int MinSubjectLength = 3;
    public const int MaxSubjectLength = 200;

    private readonly ISupportTicketRepository _tickets;
    private readonly ISupportThrottleRepository _throttle;
    private readonly IServerClock _clock;
    private readonly IPermissionService _permissions;
    private readonly IAuditLog _audit;
    private readonly ITelegramSupportBot? _telegram;
    private readonly ISystemLimits? _limits;
    private readonly ISupportSenderProfileSource? _profiles;

    /// <param name="telegram">
    /// Telegram şlüzü. <c>null</c> = bot qurulmayıb — bu, XƏTA DEYİL: müştərilərin bir hissəsi
    /// Telegram istifadə etmir və müraciət onsuz da proqram daxilində tam işləyir.
    /// </param>
    /// <param name="limits">
    /// <c>TELEGRAM_NOTIFY_MODE</c> mənbəyi. <c>null</c> olduqda
    /// <see cref="TelegramNotifyMode.All"/> qəbul edilir (bax
    /// <see cref="TelegramNotifyModeExtensions.ParseOrAll"/> — «çatmayan bildiriş daha bahalıdır»).
    /// </param>
    /// <param name="profiles">
    /// Telegram başlığındakı üç sətrin (filial, ad, vəzifə) mənbəyi. <c>null</c> olduqda başlıq
    /// tire ilə göndərilir — mesajın özü daha vacibdir, başlığa görə göndərişi ləğv etmirik.
    /// </param>
    public SupportChatUseCase(
        ISupportTicketRepository tickets,
        ISupportThrottleRepository throttle,
        IServerClock clock,
        IPermissionService permissions,
        IAuditLog audit,
        ITelegramSupportBot? telegram = null,
        ISystemLimits? limits = null,
        ISupportSenderProfileSource? profiles = null)
    {
        _tickets = tickets;
        _throttle = throttle;
        _clock = clock;
        _permissions = permissions;
        _audit = audit;
        _telegram = telegram;
        _limits = limits;
        _profiles = profiles;
    }

    /// <summary>
    /// Mesaj göndərir; həmin kanalda açıq müraciət yoxdursa yenisini açır.
    /// <para>
    /// KANAL DƏYİŞMİR: mövcud açıq müraciət tapılırsa mesaj ONUN kanalına düşür.
    /// Orta yerdə kanal dəyişsəydi, yazışmanın yarısı CEO qutusunda, yarısı hazırlayıcıda qalardı.
    /// </para>
    /// </summary>
    public async Task<SupportChatResult> SendAsync(
        Guid tenantId,
        Guid actorId,
        string body,
        SupportChannel channel = SupportChannel.Technical,
        string subject = "",
        bool urgent = false,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new SupportChatResult(SupportChatOutcome.UntrustedClock, null);

        if (!await _permissions.HasPermissionAsync(TenantScope.Create(tenantId), actorId, PermissionCatalog.DbKey(Permission.CanContactSupport), ct)
                .ConfigureAwait(false))
        {
            await _audit.WriteAsync("support.send.denied", actorId, auditScope, ct).ConfigureAwait(false);
            return new SupportChatResult(SupportChatOutcome.Denied, null);
        }

        // Faza 12.1 — GÖNDƏRMƏDƏN ƏVVƏL sürət qapısı.
        var throttleScope = TenantScope.Create(tenantId);
        var lockedUntil = await _throttle.LockoutUntilAsync(throttleScope, actorId, ct).ConfigureAwait(false);
        if (lockedUntil is DateTimeOffset until && until > now)
            return new SupportChatResult(SupportChatOutcome.RateLimited, null, until);

        var cleaned = CleanBody(body);
        if (cleaned is null)
            return new SupportChatResult(SupportChatOutcome.InvalidBody, null);

        var ticketId = await _tickets.FindOpenTicketAsync(tenantId, channel, actorId, ct).ConfigureAwait(false);
        if (ticketId is null)
        {
            var subjectResolved = string.IsNullOrWhiteSpace(subject)
                ? DeriveSubjectFrom(cleaned)
                : subject.Trim();
            if (subjectResolved.Length < MinSubjectLength || subjectResolved.Length > MaxSubjectLength)
                return new SupportChatResult(SupportChatOutcome.InvalidSubject, null);
            ticketId = Guid.NewGuid();
            await _tickets.OpenTicketAsync(ticketId.Value, tenantId, actorId,
                subjectResolved, channel, urgent, now, ct).ConfigureAwait(false);
        }
        else if (urgent)
        {
            await _tickets.RaiseUrgencyAsync(ticketId.Value, ct).ConfigureAwait(false);
        }

        var messageId = Guid.NewGuid();
        await _tickets.AppendMessageAsync(messageId, ticketId.Value, actorId,
            cleaned, isFromDeveloper: false, fromTelegram: false, now, ct).ConfigureAwait(false);

        // Faza 12.1 — sayğac YALNIZ uğurlu mesajdan sonra artır.
        await _throttle.RegisterMessageAsync(throttleScope, actorId, now, ct).ConfigureAwait(false);

        // AVTOMATİK KEÇİD 1 (tg1.md Faza 6): işçi cavab yazdıqda söhbət Open-ə qayıdır.
        // Wave 7: tenant-scope-lu oxu — çağıran işçi öz tenant-ının müraciətinə düşür.
        var scope = TenantScope.Create(tenantId);
        var thread = await _tickets.GetThreadAsync(scope, ticketId.Value, ct).ConfigureAwait(false);
        if (thread is not null && thread.Status != SupportTicketStatus.Open)
        {
            await _tickets.SetStatusAsync(ticketId.Value, SupportTicketStatus.Open, now, ct).ConfigureAwait(false);
            thread = await _tickets.GetThreadAsync(scope, ticketId.Value, ct).ConfigureAwait(false);
        }

        // TELEGRAM İTƏLƏMƏSİ — mesaj DB-yə yazıldıqdan SONRA.
        // Sıra vacibdir: əvvəl göndərsəydik və yazma sınsaydı, hazırlayıcı proqramda
        // qarşılığı olmayan bir bildiriş alardı və müraciəti tapa bilməzdi.
        if (thread is not null)
            await PushToTelegramAsync(scope, thread, messageId, cleaned, actorId, ct).ConfigureAwait(false);

        return new SupportChatResult(SupportChatOutcome.Ok, thread);
    }

    /// <summary>
    /// Texniki müraciəti Telegram-a itələyir — <b>UĞURSUZLUQ İŞİ DAYANDIRMIR</b>.
    ///
    /// <para>
    /// <b>NƏ SINMIŞDI:</b> <see cref="ITelegramSupportBot"/> portu, onun Postgres-dən
    /// konfiqurasiya oxuyan implementasiyası, <c>support_messages.telegram_ref</c> /
    /// <c>telegram_sent_at</c> sütunları, hətta <c>SupportChannelExtensions.NotifiesTelegram</c>
    /// qapısı — hamısı mövcud idi, LAKİN heç bir yerdən ÇAĞIRILMIRDI. Yəni «texniki dəstək
    /// mesajı həm proqrama, həm Telegram-a düşür» davranışı C# portunda tamamilə itmişdi;
    /// ekran isə «Telegram: göndərilmədi» göstərdiyi üçün nasazlıq normal görünürdü.
    /// </para>
    ///
    /// <para>
    /// <b>NİYƏ İSTİSNA UDULUR</b> — bu, CLAUDE.md §5-dəki «audit istisna udmur» qaydasının
    /// əksi deyil, tamamlayıcısıdır: audit MƏCBURİ daxili zəmanətdir, Telegram isə XARİCİ
    /// rahatlıq kanalıdır. İnternet kəsiləndə işçinin müraciəti <c>support_messages</c>-də
    /// QALIR və proqramdakı bölmədə görünür — heç nə itmir. Tranzaksiyanı geri qaytarsaydıq,
    /// əksinə, işçi Telegram işləyənə qədər ümumiyyətlə mesaj yaza bilməzdi.
    /// Göndərilməmə GİZLƏDİLMİR: <c>telegram_sent_at</c> NULL qalır və ekran bunu
    /// «Telegram: göndərilmədi» kimi göstərir.
    /// </para>
    /// </summary>
    private async Task PushToTelegramAsync(
        TenantScope scope, SupportThread thread, Guid messageId, string body,
        Guid? authorId, CancellationToken ct)
    {
        if (_telegram is null) return;
        if (!await ShouldNotifyAsync(scope, thread, ct).ConfigureAwait(false)) return;

        var (storeName, senderName, position) =
            await ResolveProfileAsync(scope, thread.OpenedBy ?? authorId, ct).ConfigureAwait(false);

        try
        {
            var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
            var reference = await _telegram
                .SendAsync(body, storeName, senderName, position, now, ct)
                .ConfigureAwait(false);

            if (reference is null) return;   // Bot səbəbi ÖZÜ loglayır — burada təkrar susmuruq.
            await _tickets.RecordTelegramDeliveryAsync(messageId, reference, now, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Çağıranın ləğvi «uğursuzluq» deyil — kooperativ dayanma yuxarı ötürülür.
            throw;
        }
        catch (Exception)
        {
            // Səbəb bot-un öz jurnalındadır; burada mesajın DB-də qalması kifayətdir.
        }
    }

    /// <summary>
    /// Telegram qapısı — ÜÇ şərtin HAMISI ödənməlidir.
    ///
    /// <para>
    /// Kanal yoxlaması <see cref="SupportChannelExtensions.NotifiesTelegram"/>-dadır (tərifin
    /// öz yerində; CLAUDE.md §5 «qayda iki yerdə» prinsipi: burada TƏTBİQ, orada TƏRİF).
    /// </para>
    /// </summary>
    private async Task<bool> ShouldNotifyAsync(TenantScope scope, SupportThread thread, CancellationToken ct)
    {
        if (!thread.Channel.NotifiesTelegram()) return false;

        // Bağlanmış söhbətə yazılan qeyd Telegram-a TƏKRAR düşmür — məsələ həll olunub,
        // bildiriş isə yenidən diqqət tələb edərdi.
        if (!thread.IsOpen) return false;

        if (_limits is null) return true;

        var raw = await _limits
            .GetStringAsync(scope, SystemLimitKey.TelegramNotifyMode, ct)
            .ConfigureAwait(false);
        return TelegramNotifyModeExtensions.ParseOrAll(raw).Allows(thread.IsUrgent);
    }

    /// <summary>
    /// Telegram başlığındakı üç sətir.
    ///
    /// <para>
    /// Mənbə SÖHBƏTİN SAHİBİDİR, mesajın müəllifi deyil: hazırlayıcı öz cavabını Telegram-da
    /// görəndə də başlıqda MÜRACİƏT EDƏNİ görməlidir — əks halda qrup söhbətində «kimin işi
    /// idi?» sualı cavabsız qalardı.
    /// </para>
    /// </summary>
    private async Task<(string StoreName, string SenderName, string Position)> ResolveProfileAsync(
        TenantScope scope, Guid? employeeId, CancellationToken ct)
    {
        const string Unknown = "—";
        if (_profiles is null || employeeId is null) return (Unknown, Unknown, Unknown);
        try
        {
            var p = await _profiles.GetAsync(scope, employeeId.Value, ct).ConfigureAwait(false);
            if (p is null) return (Unknown, Unknown, Unknown);
            return (Dash(p.StoreName), Dash(p.FullName), Dash(p.Position));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Profil oxunmadısa da mesaj GETMƏLİDİR — başlıq bəzəkdir, məzmun işdir.
            return (Unknown, Unknown, Unknown);
        }

        static string Dash(string? s) => string.IsNullOrWhiteSpace(s) ? "—" : s.Trim();
    }

    /// <summary>Söhbətin statusunu dəyişir və audit-ə düşür — dörd düymənin hamısı bu metoddan keçir.</summary>
    public async Task<SupportChatResult> SetStatusAsync(
        Guid tenantId, Guid actorId, Guid ticketId, SupportTicketStatus target, CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new SupportChatResult(SupportChatOutcome.UntrustedClock, null);

        // Wave 7: tenant-scope-lu oxu — status dəyişikliyi öz tenant-ının müraciətinə düşür.
        var scope = TenantScope.Create(tenantId);
        var thread = await _tickets.GetThreadAsync(scope, ticketId, ct).ConfigureAwait(false);
        if (thread is null)
            return new SupportChatResult(SupportChatOutcome.NotFound, null);

        try { thread.Status.AssertTransitionAllowed(target); }
        catch (InvalidOperationException)
        {
            return new SupportChatResult(SupportChatOutcome.InvalidState, thread);
        }

        if (thread.Status == target)
            return new SupportChatResult(SupportChatOutcome.Ok, thread);

        await _tickets.SetStatusAsync(ticketId, target, now, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"SUPPORT_TICKET_{target}:{ticketId}", actorId, scope, ct).ConfigureAwait(false);
        var refreshed = await _tickets.GetThreadAsync(scope, ticketId, ct).ConfigureAwait(false);
        return new SupportChatResult(SupportChatOutcome.Ok, refreshed);
    }

    private static string? CleanBody(string raw)
    {
        var cleaned = (raw ?? string.Empty).Trim();
        if (cleaned.Length < MinBodyLength || cleaned.Length > MaxBodyLength) return null;
        return cleaned;
    }

    /// <summary>
    /// Boş mövzu ilə müraciət açmaq hazırlayıcı inbox-unda «(başlıqsız)» sətirlər yaradar
    /// və 21 tenant-ın müraciətini bir-birindən ayırmaq çətinləşərdi.
    /// </summary>
    private static string DeriveSubjectFrom(string body)
    {
        var words = body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var snippet = string.Join(' ', words[..Math.Min(8, words.Length)]);
        if (snippet.Length > MaxSubjectLength) snippet = snippet[..MaxSubjectLength];
        if (snippet.Length < MinSubjectLength) snippet = snippet.PadRight(MinSubjectLength, '·');
        return snippet;
    }
}

public enum SupportChatOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    Denied = 2,
    RateLimited = 3,
    InvalidBody = 4,
    InvalidSubject = 5,
    NotFound = 6,
    InvalidState = 7,
}

public sealed record SupportChatResult(
    SupportChatOutcome Outcome,
    SupportThread? Thread,
    DateTimeOffset? LockedUntil = null);

/// <summary>
/// support_tickets + support_messages — tenant tərəfi.
/// <remarks>
/// <b>Wave 7 tenant izolyasiyası:</b> <c>GetThreadAsync(Guid, ...)</c> köhnə imzası
/// başqa tenant-ın ticket-ini id ilə oxumağa imkan verirdi (support-desk cross-tenant
/// leak vektoru — bax <c>docs/TENANT_ISOLATION_ANALYSIS.md</c> §2.2). Yeni çağırılar
/// <see cref="GetThreadAsync(TenantScope, Guid, CancellationToken)"/> overload-una
/// köçürülməlidir; SQL-də <c>WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)</c>
/// tətbiq edilir və Root scope halında filter atılır.
/// </remarks>
/// </summary>
public interface ISupportTicketRepository
{
    Task<Guid?> FindOpenTicketAsync(Guid tenantId, SupportChannel channel, Guid openedBy, CancellationToken ct = default);
    Task OpenTicketAsync(Guid ticketId, Guid tenantId, Guid openedBy, string subject,
        SupportChannel channel, bool urgent, DateTimeOffset createdAt, CancellationToken ct = default);

    /// <summary>Wave 7-dən əvvəlki tenant-siz oxu — cross-tenant sızma riski var.</summary>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<SupportThread?> GetThreadAsync(Guid ticketId, CancellationToken ct = default);

    /// <summary>
    /// Tenant-scope-lu oxu. Adi scope halında <c>WHERE id = @id AND tenant_id = @tenantId</c>
    /// tətbiq olunur (fail-closed — cross-tenant id-üzərindən sızma qapadılır). Root scope
    /// halında filter atılır (developer support-desk cross-tenant oxu üçün).
    /// <para>
    /// <b>Default impl:</b> köhnə tenant-siz metoda düşür — test/in-memory adapter-ləri
    /// override etməyə məcbur DEYİL. Real Postgres adapter-i
    /// (<c>SupabaseSupportTicketRepository</c>) override edir və <c>tenant_id</c> filterini əlavə edir.
    /// </para>
    /// </summary>
    Task<SupportThread?> GetThreadAsync(TenantScope tenantScope, Guid ticketId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetThreadAsync(ticketId, ct);
#pragma warning restore CS0618
    }

    Task AppendMessageAsync(Guid messageId, Guid ticketId, Guid? senderId, string body,
        bool isFromDeveloper, bool fromTelegram, DateTimeOffset createdAt, CancellationToken ct = default);
    Task SetStatusAsync(Guid ticketId, SupportTicketStatus status, DateTimeOffset at, CancellationToken ct = default);
    Task RaiseUrgencyAsync(Guid ticketId, CancellationToken ct = default);

    /// <summary>
    /// Telegram çatdırılmasının izini mesaj sətrinə yazır (<c>telegram_ref</c>,
    /// <c>telegram_sent_at</c>).
    ///
    /// <para>
    /// <b>Niyə default implementasiya YOXDUR:</b> sükutlu no-op burada «göndərildi, amma iz
    /// qalmadı» vəziyyəti yaradardı — ekran «göndərilmədi» göstərər, hazırlayıcı isə mesajı
    /// Telegram-da görərdi. İki tərəfin bir-birinə zidd məlumat görməsi ən çətin tapılan
    /// nasazlıq növüdür, ona görə hər implementasiya bunu AÇIQ şəkildə cavablandırmalıdır.
    /// </para>
    /// </summary>
    Task RecordTelegramDeliveryAsync(
        Guid messageId, string reference, DateTimeOffset sentAt, CancellationToken ct = default);
}

/// <summary>
/// Telegram başlığı üçün göndərənin üç sətri.
///
/// <para>
/// <b>Niyə use-case faylının yanında, <c>Core/Interfaces/</c>-də deyil:</b> port
/// <see cref="SupportSenderProfile"/> qaytarır, o isə bu use-case-in öz strukturudur —
/// <c>Core/Interfaces/</c>-ə qoysaydıq Core → UseCase asılılığı yaranardı (CLAUDE.md §3).
/// </para>
/// </summary>
public interface ISupportSenderProfileSource
{
    Task<SupportSenderProfile?> GetAsync(
        TenantScope tenantScope, Guid employeeId, CancellationToken ct = default);
}

/// <summary>Filial adı, işçinin tam adı, vəzifəsi — Telegram mesajının başlığı.</summary>
public sealed record SupportSenderProfile(string StoreName, string FullName, string Position);

/// <summary>
/// Faza 12.1 — mesaj sürət sayğacının iki primitivi. Riyaziyyat DB trigger-indədir
/// (qəsdən dar port: geniş səth sayğacı tətbiq tərəfdən manipulyasiya edilə bilən edərdi).
/// <para>
/// <b>Wave 10:</b> tenant scope məcburidir — köhnə <c>Guid tenantId</c> imzaları RLS
/// bypass vektoru idi (bax <see cref="ISupportTicketRepository"/> başlığı). Yeni impl-lər
/// <see cref="TenantScope"/> overload-larını override edir, köhnələr default olaraq
/// scope-a köçürülür.
/// </para>
/// </summary>
public interface ISupportThrottleRepository
{
    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<DateTimeOffset?> LockoutUntilAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default);

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task RegisterMessageAsync(Guid tenantId, Guid employeeId, DateTimeOffset at, CancellationToken ct = default);

    /// <summary>
    /// Tenant-scope-lu lockout oxusu. Real impl bağlantıda <c>app.tenant_id</c> GUC-unu
    /// qurur (RLS ikinci qapı); Root scope halında filter atılır.
    /// </summary>
    Task<DateTimeOffset?> LockoutUntilAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        var tid = tenantScope?.IsRoot == true ? Guid.Empty : tenantScope!.TenantId;
        return LockoutUntilAsync(tid, employeeId, ct);
#pragma warning restore CS0618
    }

    /// <summary>Tenant-scope-lu sayğac artımı — real impl DB funksiyasını scope içində çağırır.</summary>
    Task RegisterMessageAsync(TenantScope tenantScope, Guid employeeId, DateTimeOffset at, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        var tid = tenantScope?.IsRoot == true ? Guid.Empty : tenantScope!.TenantId;
        return RegisterMessageAsync(tid, employeeId, at, ct);
#pragma warning restore CS0618
    }
}
