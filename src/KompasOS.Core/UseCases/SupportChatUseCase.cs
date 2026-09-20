using System;
using System.Collections.Generic;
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
                subjectResolved, channel, urgent, now, null, null, ct).ConfigureAwait(false);
        }
        else if (urgent)
        {
            await _tickets.RaiseUrgencyAsync(auditScope, ticketId.Value, ct).ConfigureAwait(false);
        }

        var messageId = Guid.NewGuid();
        await _tickets.AppendMessageAsync(auditScope, messageId, ticketId.Value, actorId,
            cleaned, isFromDeveloper: false, fromTelegram: false, now, ct).ConfigureAwait(false);

        // Faza 12.1 — sayğac YALNIZ uğurlu mesajdan sonra artır.
        await _throttle.RegisterMessageAsync(throttleScope, actorId, now, ct).ConfigureAwait(false);

        // AVTOMATİK KEÇİD 1 (tg1.md Faza 6): işçi cavab yazdıqda söhbət Open-ə qayıdır.
        // Wave 7: tenant-scope-lu oxu — çağıran işçi öz tenant-ının müraciətinə düşür.
        var scope = TenantScope.Create(tenantId);
        var thread = await _tickets.GetThreadAsync(scope, ticketId.Value, ct).ConfigureAwait(false);
        if (thread is not null && thread.Status != SupportTicketStatus.Open)
        {
            await _tickets.SetStatusAsync(scope, ticketId.Value, SupportTicketStatus.Open, now, ct).ConfigureAwait(false);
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
            await _tickets.RecordTelegramDeliveryAsync(scope, messageId, reference, now, ct).ConfigureAwait(false);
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

    /// <summary>
    /// FİLİALLAR ARASI danışıq — <b>A filialından B filialına</b>.
    ///
    /// <para>
    /// <b>Niyə ayrıca metod, <see cref="SendAsync"/>-ə iki parametr əlavə etmək DEYİL:</b>
    /// bu marşrutun qapıları FƏRQLİDİR — modul açarı, rol həddi və «aktor həqiqətən mənbə
    /// filialın işçisidirmi» yoxlaması yalnız burada var. Onları ümumi metoda salsaydıq, hər
    /// texniki müraciət də üç lazımsız qapıdan keçər və biri səhv işləyəndə texniki dəstək
    /// də sükutla bağlanardı.
    /// </para>
    ///
    /// <para>
    /// <b>Mövcud danışıq İKİ FİLİAL cütü ilə tapılır, «kim açdı» ilə DEYİL:</b> A filialının
    /// müdiri danışığı başlayıb, sonra növbəçi satıcı davam edirsə, bu, EYNİ söhbətdir.
    /// Aktora görə axtarsaydıq hər işçi öz ayrıca sətrini açar və B filialı eyni mövzuda
    /// beş fərqli yazışma görərdi.
    /// </para>
    ///
    /// <para>
    /// <b>Telegram-a ÇIXMIR</b> — <c>SupportChannel.Branch.NotifiesTelegram()</c> false
    /// qaytarır, yəni şirkətdaxili trafik hazırlayıcının qrupuna düşmür.
    /// </para>
    /// </summary>
    public async Task<SupportChatResult> SendToBranchAsync(
        Guid tenantId,
        Guid actorId,
        SystemRole actorRole,
        string body,
        Guid fromStoreId,
        Guid toStoreId,
        string subject = "",
        bool urgent = false,
        CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new SupportChatResult(SupportChatOutcome.UntrustedClock, null);

        // ── Qapı 1: modul açarı ──
        if (!await BranchChatEnabledAsync(scope, ct).ConfigureAwait(false))
            return new SupportChatResult(SupportChatOutcome.ModuleDisabled, null);

        // ── Qapı 2: icazə flag-ı ──
        // `CanUseBranchChat`, `CanContactSupport` DEYİL — sonuncu hazırlayıcı ilə əlaqə
        // hüququdur və mağaza pilləsində yoxdur (bax `Permission.CanUseBranchChat` şərhi).
        if (!await _permissions.HasPermissionAsync(scope, actorId, PermissionCatalog.DbKey(Permission.CanUseBranchChat), ct)
                .ConfigureAwait(false))
        {
            await _audit.WriteAsync("support.branch.denied", actorId, scope, ct).ConfigureAwait(false);
            return new SupportChatResult(SupportChatOutcome.Denied, null);
        }

        // ── Qapı 3: tərəflərin forması ──
        // DB CHECK-i (`chk_support_branch_target`) eyni qaydanı tətbiq edir; burada onu
        // ƏVVƏLCƏDƏN tuturuq ki, istifadəçi 23514 xam xətası deyil, anlaşılan səbəb görsün.
        if (fromStoreId == Guid.Empty || toStoreId == Guid.Empty || fromStoreId == toStoreId)
            return new SupportChatResult(SupportChatOutcome.InvalidBranchTarget, null);

        // ── Qapı 4: aktor HƏQİQƏTƏN mənbə filialın işçisidirmi ──
        //
        // Mənbə filial ekrandan gəlir, yəni çağıran tərəfdən verilən dəyərdir. Onu olduğu
        // kimi qəbul etsəydik, hər kəs istənilən filialın adından yaza bilərdi — və yazışma
        // audit baxımından yalançı olardı. Ona görə filial BAZADAN, işçinin öz sətrindən
        // oxunur.
        if (!await BelongsToStoreAsync(scope, actorId, fromStoreId, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("support.branch.wrong_store", actorId, scope, ct).ConfigureAwait(false);
            return new SupportChatResult(SupportChatOutcome.NotMemberOfSourceStore, null);
        }

        // ── Sürət qapısı — göndərmədən ƏVVƏL ──
        var lockedUntil = await _throttle.LockoutUntilAsync(scope, actorId, ct).ConfigureAwait(false);
        if (lockedUntil is DateTimeOffset until && until > now)
            return new SupportChatResult(SupportChatOutcome.RateLimited, null, until);

        var cleaned = CleanBody(body);
        if (cleaned is null)
            return new SupportChatResult(SupportChatOutcome.InvalidBody, null);

        var ticketId = await _tickets
            .FindOpenBranchTicketAsync(tenantId, fromStoreId, toStoreId, ct).ConfigureAwait(false);

        if (ticketId is null)
        {
            // ── ROL HƏDDİ — YALNIZ BURADA ──
            //
            // `INTER_BRANCH_ALLOWED_ROLES` sualı «kim BAŞLADA bilər»dir, «kim yaza bilər»
            // deyil. Hədd hər mesaja tətbiq olunsaydı, mağaza müdirinin başladığı danışıqda
            // növbəçi satıcı CAVAB VERƏ BİLMƏZDİ — qarşı filial sual verər, cavab isə
            // müdir gələnə qədər gözləyərdi. Söhbətin yarısını bloklamaq onu söhbət
            // olmaqdan çıxarır.
            //
            // İki idarəetmə səviyyəsi QƏSDƏN fərqlidir:
            //   • `can_use_branch_chat` icazəsi — Root İŞÇİ-İŞÇİ verir/alır (kim ümumiyyətlə
            //     iştirak edə bilər);
            //   • bu hədd — ROL səviyyəsində «kim təşəbbüs göstərə bilər».
            var allowedRoles = _limits is null
                ? InterBranchChatPolicy.EveryoneValue
                : await _limits.GetStringAsync(scope, SystemLimitKey.InterBranchAllowedRoles, ct)
                    .ConfigureAwait(false);
            if (!InterBranchChatPolicy.CanStart(allowedRoles, actorRole))
            {
                await _audit.WriteAsync("support.branch.role_denied", actorId, scope, ct).ConfigureAwait(false);
                return new SupportChatResult(SupportChatOutcome.RoleNotAllowed, null);
            }

            var subjectResolved = string.IsNullOrWhiteSpace(subject)
                ? DeriveSubjectFrom(cleaned)
                : subject.Trim();
            if (subjectResolved.Length < MinSubjectLength || subjectResolved.Length > MaxSubjectLength)
                return new SupportChatResult(SupportChatOutcome.InvalidSubject, null);

            // ── YARIŞ QAPAĞI: «oxu-yenidən» (read-again) ──
            //
            // NƏ SINMIŞDI: yuxarıdakı `FindOpenBranchTicketAsync` (SELECT) ilə bu
            // `OpenTicketAsync` (INSERT) arasında NƏ tranzaksiya, NƏ kilid var — ikisi ayrı
            // bağlantıda icra olunur. A filialının satıcısı B-yə, EYNİ ANDA B filialının
            // satıcısı A-ya yazanda hər iki SELECT `null` qaytarır və HƏR İKİSİ bilet açır.
            // Nəticədə eyni cütlük üçün İKİ açıq danışıq yaranır; sonrakı mesajları
            // `ORDER BY created_at DESC LIMIT 1` yalnız daha yenisinə yönəldir və köhnə
            // biletdəki mesajlar YETİM qalır — «bütün loglar bir yerdə» tələbi pozulur.
            //
            // MÜDAFİƏ İKİ YERDƏDİR (CLAUDE.md §5):
            //   • DB — `uq_support_branch_open_pair` qismən unikal indeksi
            //     (`installer/migrations/010-support-branch-pair-uniqueness.sql`); açar
            //     SİMMETRİKDİR, yəni (A→B) ilə (B→A) eyni sətir sayılır.
            //   • Kod — bu blok: indeks pozuntusunu YARIŞIN NƏTİCƏSİ kimi oxuyur.
            //
            // NİYƏ SƏHV DEYİL, «uduzduq» KİMİ OXUNUR: istifadəçinin niyyəti «B filialı ilə
            // danışığa mesaj yaz» idi, «məhz MƏNİM açdığım bileti yarat» deyil. Uduzan tərəfi
            // xəta ilə dayandırsaydıq, o, eyni düyməni ikinci dəfə basanda onsuz da qalibin
            // biletinə düşəcəkdi — yəni xəta yalnız bir artıq klik tələb edərdi, heç nəyi
            // qorumadan. Ona görə mövcud bilet YENİDƏN OXUNUR və mesaj ORA yazılır.
            //
            // NİYƏ `PostgresException` DEYİL, tipli domen istisnası: Core Npgsql-a istinad
            // EDƏ BİLMƏZ (CLAUDE.md §3 qat sırası). Port `OpenTicketAsync` müqaviləsində
            // «artıq mövcuddur» siqnalını `DuplicateBranchConversationException` ilə verir;
            // `SqlState 23505` → indeks adı → istisna tərcüməsi Infrastructure-dadır
            // (eyni naxış: `SupabaseFineRepository.TranslateUniqueViolation`).
            var candidateId = Guid.NewGuid();
            bool openedByUs;
            try
            {
                await _tickets.OpenTicketAsync(candidateId, tenantId, actorId, subjectResolved,
                    SupportChannel.Branch, urgent, now, fromStoreId, toStoreId, ct).ConfigureAwait(false);
                ticketId = candidateId;
                openedByUs = true;
            }
            catch (DuplicateBranchConversationException ex)
            {
                ticketId = await _tickets
                    .FindOpenBranchTicketAsync(tenantId, fromStoreId, toStoreId, ct).ConfigureAwait(false);

                // Qalibin bileti indeks pozuntusu ilə oxu arasında BAĞLANDIsa, qismən indeks
                // artıq onu əhatə etmir və yenidən oxu boş qayıdır. Bu, nadir, lakin real
                // haldır — sükutla yeni bilet AÇMIRIQ (bu, məhz aradan qaldırdığımız
                // dublikatı geri gətirərdi) və sükutla uğurlu da saymırıq: səbəb açıq deyilir.
                if (ticketId is null)
                    throw new InvalidOperationException(
                        "Bu iki filial arasındakı danışıq eyni anda qarşı tərəfdən açıldı və " +
                        "dərhal bağlandı. Mesajı təkrar göndərin.", ex);

                openedByUs = false;
            }

            // İştirakçılar görünürlük qaydasının mənbəyidir (RLS onlara baxır). Bilet
            // açılandan DƏRHAL sonra yazılır — əks halda qarşı filial öz danışığını görməzdi.
            //
            // YARIŞI UDUZDUQSA DA çağırılır: qalib bileti INSERT edib, iştirakçıları isə hələ
            // yazmamış ola bilər, yəni bizim mesajımız görünürlük sətri olmayan biletə düşərdi.
            // Təkrar yazı təhlükəsizdir — `uq_support_participants_ticket_store` +
            // `ON CONFLICT DO NOTHING` (bax `AddParticipantsAsync` müqaviləsi).
            await _tickets.AddParticipantsAsync(ticketId.Value, tenantId,
                new[] { fromStoreId, toStoreId }, actorId, now, ct).ConfigureAwait(false);

            // Audit iki halı AYIRD EDİR: danışığı biz açdıq, yoxsa yarışda uduzub qalibin
            // biletinə qoşulduq. Eyni açarla yazsaydıq, jurnalda bir cütlük üçün iki «opened»
            // sətri görünər və dublikat qüsurunun GERİ QAYITDIĞI təəssüratı yaranardı.
            await _audit.WriteAsync(
                openedByUs ? $"support.branch.opened:{ticketId}" : $"support.branch.joined_race:{ticketId}",
                actorId, scope, ct).ConfigureAwait(false);
        }
        else if (urgent)
        {
            await _tickets.RaiseUrgencyAsync(scope, ticketId.Value, ct).ConfigureAwait(false);
        }

        var messageId = Guid.NewGuid();
        await _tickets.AppendMessageAsync(scope, messageId, ticketId.Value, actorId,
            cleaned, isFromDeveloper: false, fromTelegram: false, now, ct).ConfigureAwait(false);

        await _throttle.RegisterMessageAsync(scope, actorId, now, ct).ConfigureAwait(false);

        var thread = await _tickets.GetThreadAsync(scope, ticketId.Value, ct).ConfigureAwait(false);
        if (thread is not null && thread.Status != SupportTicketStatus.Open)
        {
            await _tickets.SetStatusAsync(scope, ticketId.Value, SupportTicketStatus.Open, now, ct).ConfigureAwait(false);
            thread = await _tickets.GetThreadAsync(scope, ticketId.Value, ct).ConfigureAwait(false);
        }

        return new SupportChatResult(SupportChatOutcome.Ok, thread);
    }

    /// <summary>
    /// <c>INTER_BRANCH_CHAT_ENABLED</c>. Mənbə yoxdursa AÇIQ sayılır — funksiyanı sükutla
    /// söndürmək, onu sükutla açmaqdan daha pisdir (yazışma onsuz da şirkətdaxilidir).
    /// </summary>
    private async Task<bool> BranchChatEnabledAsync(TenantScope scope, CancellationToken ct)
    {
        if (_limits is null) return true;
        return await _limits.GetBoolAsync(scope, SystemLimitKey.InterBranchChatEnabled, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Aktorun filialı BAZADAN oxunur — ekrandan gələn dəyərə etibar edilmir.
    ///
    /// <para>
    /// <b>İki qanuni hal var:</b>
    /// </para>
    /// <list type="number">
    ///   <item>
    ///     İşçi bir filiala BAĞLIDIR (<c>employees.store_id</c> doludur) — o zaman yalnız
    ///     ÖZ filialının adından yaza bilər. Əks halda satıcı qonşu mağazanın adından
    ///     yazışma aparar və audit izi yalançı olardı.
    ///   </item>
    ///   <item>
    ///     İşçi HEÇ BİR filiala bağlı deyil (<c>store_id IS NULL</c> — CEO, Admin, HR kimi
    ///     mərkəzi ofis rolları) — o zaman istənilən filialın adından yaza bilər.
    ///     <b>Bu, boşluq deyil:</b> «bağlı deyil» faktı da SERVER sətrindən oxunur, çağıranın
    ///     iddiasından yox. Mərkəzi ofisi bloklasaydıq, CEO filiallar arası yazışmaya
    ///     ümumiyyətlə qoşula bilməzdi.
    ///   </item>
    /// </list>
    ///
    /// <para>
    /// Profil mənbəyi qoşulmayıbsa (in-memory/test qurğusu) yoxlama keçilir — alternativ
    /// «heç kim yaza bilməsin» olardı və funksiyanı tamamilə ölü edərdi. Real quraşdırmada
    /// mənbə həmişə qoşuludur (DI).
    /// </para>
    /// </summary>
    private async Task<bool> BelongsToStoreAsync(
        TenantScope scope, Guid actorId, Guid storeId, CancellationToken ct)
    {
        if (_profiles is null) return true;
        var profile = await _profiles.GetAsync(scope, actorId, ct).ConfigureAwait(false);

        // İşçi sətri tapılmadısa yazmağa icazə YOXDUR — naməlum aktor filial adından danışa bilməz.
        if (profile is null) return false;

        return profile.StoreId is null || profile.StoreId.Value == storeId;
    }

    /// <summary>
    /// DƏSTƏK TƏRƏFİN CAVABI (hazırlayıcı / CEO / HR ucu) — <b>İKİ KANAL SİNXRON</b>.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> cavab yolu ümumiyyətlə Core-dan KEÇMİRDİ. Ekran birbaşa UI
    /// qatındakı <c>ISupportInboxSource.AppendReplyAsync</c> adapterinə yazırdı, yəni:
    /// icazə yoxlanılmırdı (qutuya girə bilən hər kəs cavab yaza bilərdi), audit sətri
    /// yazılmırdı və — ən görünəni — <b>cavab Telegram-a HEÇ VAXT getmirdi</b>. İşçi
    /// müraciətini Telegram-da görürdü, cavabı isə yalnız proqrama girəndə tapırdı.
    /// Faylın öz şərhi bunu «Core-a hazırlayıcı-tərəf reply use-case-i əlavə edilənədək»
    /// müvəqqəti həll adlandırırdı; bu metod həmin borcu bağlayır.
    /// </para>
    ///
    /// <para>
    /// <b>İcazə KANALA görə seçilir:</b> texniki müraciəti hazırlayıcı
    /// (<c>can_view_technical_support</c>), daxili müraciəti isə şirkətin öz idarəçisi
    /// (<c>can_view_internal_requests</c>) cavablayır. Tək flag işlətsəydik, texniki dəstəyə
    /// baxan vendor işçisi eyni zamanda müştərinin kadr şikayətlərini də oxuya bilərdi.
    /// </para>
    ///
    /// <para>
    /// <b>Status QƏSDƏN dəyişmir:</b> cavab yazmaq «həll olundu» demək deyil. Keçid
    /// operatorun AÇIQ qərarıdır və <see cref="SetStatusAsync"/>-dan keçir — orada audit
    /// sətri də yazılır.
    /// </para>
    /// </summary>
    public async Task<SupportChatResult> ReplyAsync(
        Guid tenantId,
        Guid actorId,
        Guid ticketId,
        string body,
        CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new SupportChatResult(SupportChatOutcome.UntrustedClock, null);

        var thread = await _tickets.GetThreadAsync(scope, ticketId, ct).ConfigureAwait(false);
        if (thread is null)
            return new SupportChatResult(SupportChatOutcome.NotFound, null);

        var required = RequiredReplyPermission(thread.Channel);
        if (!await _permissions.HasPermissionAsync(scope, actorId, PermissionCatalog.DbKey(required), ct)
                .ConfigureAwait(false))
        {
            await _audit.WriteAsync($"support.reply.denied:{ticketId}", actorId, scope, ct).ConfigureAwait(false);

            // Rədd halında `thread` QAYTARILMIR (null) — obyektin içində mesaj GÖVDƏLƏRİ var.
            //
            // NƏ SINMIŞDI: bu metod tarixən rədd cavabı ilə BİRLİKDƏ bütöv thread-i
            // qaytarırdı, yəni icazə qapısı yazını bloklayır, OXUNU isə buraxırdı.
            // `can_view_internal_requests` olmayan operator daxili şikayətə cavab yazmağa
            // cəhd edəndə «Denied» alır, amma həmin şikayətin bütün mesajlarını da alırdı —
            // yəni rədd yolunun ÖZÜ məzmun kanalı idi. Qardaş metodların hamısı (`SendAsync`,
            // `SendToBranchAsync`, `SetStatusAsync`) rədd halında `null` qaytarır; bu metod
            // yeganə istisna idi.
            //
            // «Ekran onsuz da marşrut qapısının arxasındadır» arqumenti BURADA DA keçmir —
            // eynisi `SetStatusAsync` üçün deyilmişdi: marşrut qapısı domen qapısı deyil.
            return new SupportChatResult(SupportChatOutcome.Denied, null);
        }

        var cleaned = CleanBody(body);
        if (cleaned is null)
            return new SupportChatResult(SupportChatOutcome.InvalidBody, thread);

        var messageId = Guid.NewGuid();
        await _tickets.AppendMessageAsync(scope, messageId, ticketId, actorId,
            cleaned, isFromDeveloper: true, fromTelegram: false, now, ct).ConfigureAwait(false);

        await _audit.WriteAsync($"support.reply:{ticketId}", actorId, scope, ct).ConfigureAwait(false);

        var refreshed = await _tickets.GetThreadAsync(scope, ticketId, ct).ConfigureAwait(false);

        // İKİNCİ KANAL — mesaj DB-yə yazıldıqdan SONRA.
        // `PushToTelegramAsync` eyni qapılardan keçir (kanal / açıqlıq / TELEGRAM_NOTIFY_MODE),
        // yəni daxili və filial yazışması bura düşmür.
        if (refreshed is not null)
            await PushToTelegramAsync(scope, refreshed, messageId, cleaned, thread.OpenedBy, ct)
                .ConfigureAwait(false);

        return new SupportChatResult(SupportChatOutcome.Ok, refreshed);
    }

    /// <summary>
    /// Hansı flag bu kanalın söhbətini İDARƏ ETMƏYƏ icazə verir — cavab yazmaq
    /// (<see cref="ReplyAsync"/>) və status dəyişmək (<see cref="SetStatusAsync"/>) üçün EYNİ
    /// uyğunluq cədvəli.
    ///
    /// <para>
    /// Filial kanalı BURAYA düşmür: filiallar arası yazışmada «dəstək tərəf» yoxdur, iki
    /// bərabər tərəf var və hər ikisi <see cref="SendToBranchAsync"/>-dan keçir.
    /// </para>
    ///
    /// <para>
    /// <b>Metodun adı tarixidir</b> («Reply»), əhatəsi isə genişdir. Yenidən adlandırmadıq,
    /// çünki ad <c>internal</c> səth kimi regres testlərindən də çağırılır və adın dəyişməsi
    /// düzəlişin özünü gizlədərdi — uyğunluq cədvəlinin TƏK mənbə olması addan vacibdir.
    /// </para>
    /// </summary>
    internal static Permission RequiredReplyPermission(SupportChannel channel) => channel switch
    {
        SupportChannel.Technical => Permission.CanViewTechnicalSupport,
        SupportChannel.Internal => Permission.CanViewInternalRequests,
        SupportChannel.Branch => Permission.CanUseBranchChat,
        _ => Permission.CanViewTechnicalSupport,
    };

    /// <summary>
    /// Söhbətin statusunu dəyişir və audit-ə düşür — beş düymənin hamısı
    /// (<c>InProgress</c>, <c>Waiting</c>, <c>Resolved</c>, <c>Closed</c>, <c>Reopen</c>)
    /// bu metoddan keçir.
    ///
    /// <para>
    /// <b>NƏ SINMIŞDI:</b> bu metodda icazə qapısı ÜMUMİYYƏTLƏ yox idi, halbuki qardaş
    /// metodların hamısında var (<see cref="SendAsync"/> — <c>can_contact_support</c>,
    /// <see cref="SendToBranchAsync"/> — <c>can_use_branch_chat</c>, <see cref="ReplyAsync"/>
    /// — kanala görə seçilən flag). Yeganə qapı UI MARŞRUTU idi
    /// (<c>support-inbox</c> → <c>can_view_technical_support</c>) — və marşrut qapısı domen
    /// qapısı DEYİL: ekran qatından kənar hər çağıran (yeni ViewModel, arxa-fon işçisi, test
    /// qoşqusu, gələcək plugin) öz tenant-ındakı İSTƏNİLƏN bileti — HR-ə göndərilmiş DAXİLİ
    /// şikayəti və ya iki filialın BRANCH danışığını — heç bir flag olmadan bağlaya bilərdi.
    /// Audit sətri isə yazılırdı, yəni əməliyyat jurnalda tam QANUNİ görünürdü; nasazlığı
    /// sonradan tapmaq üçün heç bir iz qalmırdı.
    /// </para>
    ///
    /// <para>
    /// <b>Qapı KANALA görədir və YENİ flag İCAD EDİLMİR</b> — uyğunluq
    /// <see cref="RequiredReplyPermission"/>-dan, yəni faylın ÖZÜNDƏKİ mövcud cədvəldən gəlir.
    /// Səbəb: statusu dəyişmək cavab yazmaqla EYNİ səlahiyyət pilləsidir — hər ikisi «bu
    /// söhbəti mən idarə edirəm» deməkdir. Ayrıca <c>can_close_ticket</c> tipli 65-ci flag
    /// yaratsaydıq, Root «cavab yaza bilir, amma bağlaya bilmir» kimi mənasız kombinasiyaları
    /// idarə etməli olardı və kataloq real qərar daşımayan sətirlə şişərdi.
    /// </para>
    ///
    /// <para>
    /// <b>Qapının YERİ — thread-dən SONRA, mutasiyadan ƏVVƏL.</b> Kanal yalnız bilet
    /// yükləndikdən sonra məlum olur, ona görə qapı <see cref="ISupportTicketRepository.GetThreadAsync(TenantScope, Guid, CancellationToken)"/>
    /// çağırışından sonra dayanır; keçid yoxlamasından (<c>AssertTransitionAllowed</c>) isə
    /// ƏVVƏL, çünki əks halda icazəsiz aktor <c>InvalidState</c> ilə <c>Ok</c> arasındakı
    /// fərqdən biletin cari statusunu oxuya bilərdi.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə istisna DEYİL, <see cref="SupportChatOutcome.Denied"/>:</b> qardaş metodlar da
    /// rədd halında nəticə qaytarır. Burada <c>UnauthorizedAccessException</c> atsaydıq,
    /// eyni ekranın beş düyməsindən dördü nəticə, biri istisna qaytarardı və çağıran iki
    /// fərqli səhv yolunu paralel saxlamağa məcbur qalardı.
    /// </para>
    ///
    /// <para>
    /// <b>Rədd halında <c>Thread</c> QAYTARILMIR (null):</b> obyektin içində mesaj
    /// GÖVDƏLƏRİ var — rədd cavabını məzmun kanalına çevirmək «bölməni görmək = icazəyə malik
    /// olmaq» qaydasını pozardı. <see cref="ReplyAsync"/> də artıq EYNİ xəttdədir (əvvəl rədd
    /// halında <c>thread</c> qaytarırdı — audit zamanı düzəldildi), yəni dörd metodun
    /// hamısı rədd halında <c>null</c> qaytarır.
    /// </para>
    /// </summary>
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

        // ── İCAZƏ QAPISI (bax metod başlığı) — kanal məlum olan kimi, mutasiyadan ƏVVƏL ──
        var required = RequiredReplyPermission(thread.Channel);
        if (!await _permissions.HasPermissionAsync(scope, actorId, PermissionCatalog.DbKey(required), ct)
                .ConfigureAwait(false))
        {
            await _audit.WriteAsync($"support.status.denied:{ticketId}", actorId, scope, ct).ConfigureAwait(false);
            return new SupportChatResult(SupportChatOutcome.Denied, null);
        }

        try { thread.Status.AssertTransitionAllowed(target); }
        catch (InvalidOperationException)
        {
            return new SupportChatResult(SupportChatOutcome.InvalidState, thread);
        }

        if (thread.Status == target)
            return new SupportChatResult(SupportChatOutcome.Ok, thread);

        await _tickets.SetStatusAsync(scope, ticketId, target, now, ct).ConfigureAwait(false);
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

    /// <summary>Filiallar arası danışıq Root paneldən söndürülüb.</summary>
    ModuleDisabled = 8,

    /// <summary>Rol həddi (<c>INTER_BRANCH_ALLOWED_ROLES</c>) bu rola danışıq başlatmağa icazə vermir.</summary>
    RoleNotAllowed = 9,

    /// <summary>Hədəf filial boşdur və ya mənbə ilə eynidir.</summary>
    InvalidBranchTarget = 10,

    /// <summary>Aktor göstərilən mənbə filialın işçisi deyil.</summary>
    NotMemberOfSourceStore = 11,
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
    /// <param name="fromStoreId">Mənbə filial — <c>BRANCH</c> kanalında MƏCBURİ, digərlərində NULL.</param>
    /// <param name="toStoreId">Hədəf filial — YALNIZ <c>BRANCH</c> kanalında dolu olur.</param>
    /// <remarks>
    /// <b>İMPLEMENTASİYA MÜQAVİLƏSİ (filial yarışı):</b> <c>BRANCH</c> kanalında eyni mağaza
    /// CÜTLÜYÜ üçün ikinci AÇIQ bilet yaratmaq cəhdi
    /// <see cref="DuplicateBranchConversationException"/> ilə bildirilməlidir — XAM DB
    /// istisnası (Postgres <c>SqlState 23505</c>) yuxarı SIZMAMALIDIR, çünki Core qatı
    /// Npgsql tiplərini tanımır (CLAUDE.md §3). Use-case bu istisnanı tutub mövcud bileti
    /// YENİDƏN OXUYUR və ona qoşulur.
    /// <para>
    /// DB tərəfində <c>uq_support_branch_open_pair</c> qismən unikal indeksinin MÖVCUD olması
    /// tələb olunur (<c>installer/migrations/010-support-branch-pair-uniqueness.sql</c>).
    /// İndeks tətbiq olunmayıbsa toqquşma ümumiyyətlə baş vermir və SELECT→INSERT pəncərəsi
    /// açıq qalır — bu, qəsdən <b>fail-open</b>-dır: miqrasiyasız bazada modulu tamamilə
    /// dayandırmaq dublikat bilet riskindən daha ağır zərərdir.
    /// </para>
    /// <para>
    /// Naməlum unikal indeks (məs. birincili açar toqquşması) TƏRCÜMƏ EDİLMİR — xam istisna
    /// ötürülür (fail-loud, uydurma diaqnoz qoyulmur).
    /// </para>
    /// </remarks>
    Task OpenTicketAsync(Guid ticketId, Guid tenantId, Guid openedBy, string subject,
        SupportChannel channel, bool urgent, DateTimeOffset createdAt,
        Guid? fromStoreId, Guid? toStoreId, CancellationToken ct = default);

    /// <summary>
    /// İki filial arasındakı AÇIQ danışığı tapır (istiqamətdən asılı olmayaraq: A→B və B→A
    /// EYNİ söhbətdir — əks halda hər cavab yeni sətir açar və tarixçə ikiyə bölünərdi).
    /// </summary>
    Task<Guid?> FindOpenBranchTicketAsync(
        Guid tenantId, Guid fromStoreId, Guid toStoreId, CancellationToken ct = default);

    /// <summary>
    /// Danışığa iştirakçı filial(lar) əlavə edir. Təkrar çağırış səssizcə keçilir —
    /// <c>uq_support_participants_ticket_store</c> unikal indeksi onsuz da dublikatı rədd edir.
    /// </summary>
    Task AddParticipantsAsync(Guid ticketId, Guid tenantId, IReadOnlyList<Guid> storeIds,
        Guid? addedBy, DateTimeOffset at, CancellationToken ct = default);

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

    // ─────────────────────────────────────────────────────────────────────────
    // NİYƏ BU DÖRD METODA `TenantScope` ƏLAVƏ OLUNDU
    //
    // Postgres adapteri bağlantını `OpenScopedAsync` ilə açmalıdır — YALNIZ o,
    // `app.tenant_id` / `app.is_master` / `app.user_id` GUC-larını qurur. Həmin metodlarda
    // tenant ÜMUMİYYƏTLƏ yox idi, ona görə adapter `OpenConnectionAsync`-ə məcbur qalırdı və
    // GUC HEÇ VAXT yazılmırdı.
    //
    // NƏTİCƏ (yalnız düzgün rollu bazada görünür): `current_tenant_id()` NULL qaytarır,
    // `USING (tenant_id = NULL)` NULL verir → oxu SIFIR sətir, `WITH CHECK` NULL → yazı RƏDD.
    // Yəni dəstək modulu istehsalatda tamamilə ölü olardı. Lokal/dev DSN sahib rolla
    // qoşulduğu üçün RLS keçilir və qüsur GÖRÜNMÜR — ən təhlükəli forma.
    //
    // Ambient dəyişən seçilmədi: tenant təhlükəsizlik sərhədidir və bu kod bazasında
    // HƏMİŞƏ açıq ötürülür (`TenantScope`). Onu gizlətmək izolyasiya zəmanətini zəiflədərdi.
    // ─────────────────────────────────────────────────────────────────────────
    Task AppendMessageAsync(TenantScope tenantScope, Guid messageId, Guid ticketId, Guid? senderId, string body,
        bool isFromDeveloper, bool fromTelegram, DateTimeOffset createdAt, CancellationToken ct = default);
    Task SetStatusAsync(TenantScope tenantScope, Guid ticketId, SupportTicketStatus status, DateTimeOffset at, CancellationToken ct = default);
    Task RaiseUrgencyAsync(TenantScope tenantScope, Guid ticketId, CancellationToken ct = default);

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
        TenantScope tenantScope, Guid messageId, string reference, DateTimeOffset sentAt, CancellationToken ct = default);
}

/// <summary>
/// <c>uq_support_branch_open_pair</c> toqquşması — eyni mağaza cütlüyü üçün AÇIQ filial
/// danışığı EYNİ ANDA qarşı tərəfdən də açıldı.
///
/// <para>
/// <b>Niyə ayrıca tip, adi <c>InvalidOperationException</c> deyil:</b> use-case bu halı
/// «xəta» kimi deyil, «yarışda uduzduq» kimi emal edir — mövcud bileti yenidən oxuyub ona
/// qoşulur. Ümumi istisna tipi ilə eyni <c>catch</c>-ə DB bağlantı nasazlıqları və başqa
/// səbəblər də düşər, biz isə onları sükutla «yarış» sayıb mesajı səhv biletə yazardıq.
/// </para>
///
/// <para>
/// <b>Niyə Core/Interfaces/-də deyil, burada:</b> tip
/// <see cref="ISupportTicketRepository.OpenTicketAsync"/> müqaviləsinin bir hissəsidir, port
/// isə məhz bu faylda — use-case-in yanında — təyin olunub (CLAUDE.md §3: port UseCase-lə
/// bağlı strukturlar qaytarırsa use-case faylının yanında qalır). Eyni naxış:
/// <c>DuplicateFineSubmissionException</c> → <c>Core/Interfaces/IFineRepository.cs</c>.
/// </para>
/// </summary>
public sealed class DuplicateBranchConversationException : Exception
{
    public DuplicateBranchConversationException(
        string message, Guid tenantId, Guid fromStoreId, Guid toStoreId, Exception? inner = null)
        : base(message, inner)
    {
        TenantId = tenantId;
        FromStoreId = fromStoreId;
        ToStoreId = toStoreId;
    }

    public Guid TenantId { get; }

    /// <summary>Cəhd edilən mənbə filial. Cütlük SİMMETRİKDİR — istiqamət yalnız diaqnostika üçündür.</summary>
    public Guid FromStoreId { get; }

    /// <summary>Cəhd edilən hədəf filial.</summary>
    public Guid ToStoreId { get; }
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

/// <summary>
/// Filial adı, işçinin tam adı, vəzifəsi — Telegram mesajının başlığı.
///
/// <para>
/// <c>StoreId</c> başlıq üçün lazım deyil, LAKİN filiallar arası danışıqda aktorun mənbə
/// filiala aid olduğunu SERVERDƏN yoxlamağın yeganə yoludur. Ayrı port yaratmaq eyni sətri
/// ikinci dəfə oxumaq olardı.
/// </para>
/// </summary>
public sealed record SupportSenderProfile(
    string StoreName, string FullName, string Position, Guid? StoreId = null);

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
