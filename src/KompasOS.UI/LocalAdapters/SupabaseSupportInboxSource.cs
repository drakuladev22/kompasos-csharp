using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Developer;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.UI.LocalAdapters;

/// <summary>
/// #24/#40 — <see cref="ISupportInboxSource"/>-un Postgres implementasiyası.
///
/// <para>
/// <b>Nə sınmışdı:</b> istehsalat konteynerində <c>InMemorySupportInboxSource</c>
/// qeydiyyatdan keçmişdi və o, <b>UYDURMA müraciətlər</b> qaytarırdı — kodun içində
/// seed edilmiş sabit siyahı. Yəni Dəstək Qutusu ekranı hər açılışda eyni saxta biletləri
/// göstərirdi, real müştəri müraciəti isə heç vaxt görünmürdü. Cavab yazmaq da yalnız
/// RAM-a düşürdü və proses bağlananda itirdi.
/// </para>
///
/// <para>
/// <b>Cədvəllər canlı sxemdə VAR:</b> <c>kompasos.support_tickets</c> və
/// <c>kompasos.support_messages</c>. Yəni uydurma məlumatın heç bir texniki səbəbi yox idi.
/// </para>
///
/// <para>
/// <b>Niyə <c>ISupportInboxSource</c> UI qatındadır:</b> port ekranın oxu-modelini
/// (<see cref="TicketRecord"/>) qaytarır, domen aqreqatını yox — ona görə Core-a aid deyil.
/// İmplementasiya isə Npgsql işlətdiyi üçün UI-nin <c>LocalAdapters</c> qovluğunda, portun
/// yanında qalır (mövcud <c>InMemory</c> variantı ilə eyni yerdə).
/// </para>
/// </summary>
public sealed class SupabaseSupportInboxSource : ISupportInboxSource
{
    /// <summary>
    /// Bir sorğuda qaytarılan maksimum müraciət. <b>Root parametri DEYİL</b> — ekranın
    /// sığdırma həddidir; SLA hesablaması onsuz da ən köhnə açıq biletlərə baxır və onlar
    /// sıralamada ƏVVƏLdədir.
    /// </summary>
    public const int MaxTickets = 300;

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseSupportInboxSource> _log;

    public SupabaseSupportInboxSource(IConfigManager config, ILogger<SupabaseSupportInboxSource> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>
    /// Filial sütunları YALNIZ 009 miqrasiyasından SONRA mövcuddur.
    ///
    /// <para>
    /// <b>Nə sınmışdı (bu yoxlama əlavə edilməzdən əvvəl):</b> sorğuya birbaşa
    /// <c>t.from_store_id</c> yazılmışdı və miqrasiya tətbiq olunmamış bazada BÜTÜN dəstək
    /// qutusu <c>42703</c> ilə dayanırdı — yəni ƏVVƏLDƏN İŞLƏYƏN ekran yeni funksiya
    /// ucbatından tamamilə sıradan çıxırdı. Operator miqrasiyaları öz vaxtında tətbiq edir;
    /// aralıqda məhsul işləməlidir.
    /// </para>
    ///
    /// <para>
    /// Bir dəfə yoxlanılır və keşlənir — hər sorğuda <c>information_schema</c> oxumaq
    /// siyahının açılışını iki dəfə bahalaşdırardı.
    /// </para>
    /// </summary>
    private bool? _hasBranchColumns;

    private async Task<bool> HasBranchColumnsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_hasBranchColumns is bool known) return known;
        await using var probe = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.columns
                             WHERE table_schema = 'kompasos'
                               AND table_name = 'support_tickets'
                               AND column_name = 'from_store_id')", conn);
        var found = (bool)(await probe.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        _hasBranchColumns = found;
        if (!found)
        {
            _log.LogInformation(
                "SUPPORT_INBOX_NO_BRANCH_COLUMNS — 009 miqrasiyası hələ tətbiq olunmayıb; "
                + "filial süzgəci işçinin öz filialına görə işləyir.");
        }
        return found;
    }

    /// <summary>
    /// Filial ifadəsi SABİT İKİ sətirdən seçilir (CLAUDE.md §4 — dinamik SQL yalnız sabit
    /// siyahıdan qurulur). İstifadəçi girişi bu ifadəyə HEÇ VAXT daxil olmur.
    /// </summary>
    private static string StoreExpression(bool hasBranchColumns) =>
        hasBranchColumns ? "COALESCE(t.from_store_id, e.store_id)" : "e.store_id";

    internal static string BuildListSql(bool hasBranchColumns) =>
        ListSqlTemplate.Replace("@@STORE@@", StoreExpression(hasBranchColumns), StringComparison.Ordinal);

    /// <summary>
    /// Mesaj sayı və son mesaj vaxtı JOIN ilə DEYİL, alt-sorğu ilə gəlir: JOIN bilet sətrini
    /// mesaj sayı qədər təkrarlayardı və <c>DISTINCT</c> ilə təmizləmək sıralamanı pozardı.
    ///
    /// <para>
    /// <c>@@STORE@@</c> markeri <see cref="BuildListSql"/>-də sabit iki ifadədən biri ilə
    /// əvəzlənir — bax <see cref="StoreExpression"/>.
    /// </para>
    /// </summary>
    internal const string ListSqlTemplate = @"
        SELECT t.id, t.subject, t.status::text, t.created_at, t.first_response_at, t.closed_at,
               t.channel::text,
               (SELECT count(*) FROM kompasos.support_messages m WHERE m.ticket_id = t.id),
               (SELECT max(m.created_at) FROM kompasos.support_messages m WHERE m.ticket_id = t.id),
               -- FİLİAL: BRANCH kanalında danışığı başladan filial, digərlərində müraciəti
               -- açan işçinin filialı. COALESCE sırası vacibdir — filial danışığında
               -- `from_store_id` həmişə doludur və işçinin öz filialından daha dəqiqdir
               -- (mərkəzdən yazan CEO da konkret filialın adından danışa bilir).
               @@STORE@@,
               COALESCE(so.name, '')
          FROM kompasos.support_tickets t
          LEFT JOIN kompasos.employees e ON e.id = t.opened_by
          LEFT JOIN kompasos.stores    so ON so.id = @@STORE@@
         WHERE t.tenant_id = @tenantId
           AND (@storeId::uuid IS NULL OR @@STORE@@ = @storeId)
           AND (@channel::text IS NULL OR t.channel::text = @channel)
           AND (@status::text IS NULL OR t.status::text = @status)
           AND (@from::timestamptz IS NULL OR t.created_at >= @from)
           AND (@to::timestamptz   IS NULL OR t.created_at <= @to)
           -- Axtarış HƏM mövzuda, HƏM mesaj gövdəsində: mövzu adətən mesajın ilk səkkiz
           -- sözüdür, problemin təfərrüatı isə gövdədədir.
           AND (@search::text IS NULL
                OR t.subject ILIKE '%' || @search || '%'
                OR EXISTS (SELECT 1 FROM kompasos.support_messages m
                            WHERE m.ticket_id = t.id
                              AND m.body ILIKE '%' || @search || '%'))
         ORDER BY t.created_at DESC";

    internal const string MessagesSql = @"
        SELECT m.id, m.ticket_id, m.body, m.created_at, m.is_from_developer, m.sender_id,
               m.telegram_ref, m.telegram_sent_at, m.from_telegram
          FROM kompasos.support_messages m
         WHERE m.ticket_id = @ticketId
         ORDER BY m.created_at";

    /// <summary>
    /// Cavab yazma. <c>is_from_developer = true</c> — bu port MƏHZ dəstək tərəfinin
    /// qutusudur; işçi cavabı kiosk axınından gəlir və ora ayrı yoldur.
    /// </summary>
    internal const string InsertReplySql = @"
        INSERT INTO kompasos.support_messages (ticket_id, sender_id, is_from_developer, body)
        VALUES (@ticketId, @senderId, true, @body)";

    /// <summary>
    /// İlk cavab anı YALNIZ boşdursa doldurulur — SLA-nın «ilk cavab» ölçüsü ilk cavabın
    /// vaxtıdır; hər cavabda yenilənsəydi göstərici həmişə «indi» olardı və mənasızlaşardı.
    /// </summary>
    internal const string TouchFirstResponseSql = @"
        UPDATE kompasos.support_tickets
           SET first_response_at = COALESCE(first_response_at, now()),
               updated_at        = now()
         WHERE id = @ticketId";

    public async Task<IReadOnlyList<TicketRecord>> ListAsync(
        Guid tenantId, SupportChannel? channel, SupportTicketStatus? status,
        string? search = null, DateTimeOffset? from = null, DateTimeOffset? to = null,
        Guid? storeId = null, CancellationToken ct = default)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            // Boş siyahı SƏSSİZ deyil: operator «müraciət yoxdur» görəndə səbəbin
            // konfiqurasiya olduğunu jurnaldan tapa bilməlidir.
            _log.LogWarning("SUPPORT_INBOX_NO_DSN — Postgres bağlantısı konfiqurasiya olunmayıb.");
            return Array.Empty<TicketRecord>();
        }

        var scope = TenantScope.Create(tenantId);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        var hasBranch = await HasBranchColumnsAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            BuildListSql(hasBranch) + " LIMIT " + MaxTickets.ToString(CultureInfo.InvariantCulture),
            session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@channel", NpgsqlDbType.Text).Value =
            channel is SupportChannel c ? ChannelToDb(c) : (object)DBNull.Value;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value =
            status is SupportTicketStatus s ? StatusToDb(s) : (object)DBNull.Value;
        cmd.Parameters.Add("@search", NpgsqlDbType.Text).Value =
            string.IsNullOrWhiteSpace(search) ? (object)DBNull.Value : search.Trim();
        cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = (object?)storeId ?? DBNull.Value;
        cmd.Parameters.Add("@from", NpgsqlDbType.TimestampTz).Value = (object?)from ?? DBNull.Value;
        // Yuxarı hədd GÜNÜN SONUNA qədər: operator «31 mart»ı seçəndə həmin günün
        // müraciətlərini görməlidir, gecə 00:00-a qədər olanları yox.
        cmd.Parameters.Add("@to", NpgsqlDbType.TimestampTz).Value =
            to is DateTimeOffset t ? t.Date.AddDays(1).AddTicks(-1) : (object)DBNull.Value;

        var rows = new List<TicketRecord>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new TicketRecord(
                TicketId: r.GetGuid(0).ToString(),
                // Kirayəçi adı bu sorğuda YOXDUR: qutu onsuz da bir şirkətin daxilindədir və
                // `license_tenants`-a JOIN hər sətrə əlavə oxu qoyardı. Kanal daha faydalıdır.
                TenantName: r.IsDBNull(6) ? string.Empty : r.GetString(6),
                Subject: r.GetString(1),
                Status: r.GetString(2),
                CreatedAt: r.GetFieldValue<DateTimeOffset>(3),
                FirstResponseAt: r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4),
                ClosedAt: r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5),
                MessageCount: r.IsDBNull(7) ? 0 : (int)r.GetInt64(7),
                LastMessageAt: r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8),
                StoreId: r.IsDBNull(9) ? null : r.GetGuid(9),
                StoreName: r.IsDBNull(10) ? string.Empty : r.GetString(10)));
        }

        return rows;
    }

    public async Task<IReadOnlyList<SupportMessage>> MessagesAsync(
        Guid ticketId, CancellationToken ct = default)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return Array.Empty<SupportMessage>();

        // Mesaj sətrində `tenant_id` YOXDUR (bilet sətrindədir) — RLS `support_messages`
        // üzərində bilet üzərindən işləyir, ona görə burada Root scope AÇILMIR.
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(MessagesSql, conn);
        cmd.Parameters.Add("@ticketId", NpgsqlDbType.Uuid).Value = ticketId;

        var rows = new List<SupportMessage>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new SupportMessage(
                MessageId: r.GetGuid(0),
                TicketId: r.GetGuid(1),
                Body: r.GetString(2),
                CreatedAt: r.GetFieldValue<DateTimeOffset>(3),
                IsFromDeveloper: !r.IsDBNull(4) && r.GetBoolean(4),
                SenderId: r.IsDBNull(5) ? null : r.GetGuid(5),
                TelegramRef: r.IsDBNull(6) ? null : r.GetString(6),
                TelegramSentAt: r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7),
                FromTelegram: !r.IsDBNull(8) && r.GetBoolean(8)));
        }

        return rows;
    }

    public async Task AppendReplyAsync(
        Guid ticketId, Guid actorId, string body, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(body))
            throw new ArgumentException("Cavab mətni boş ola bilməz.", nameof(body));

        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — cavab yazıla bilmədi.");

        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);

        // Mesaj və SLA möhürü BİR tranzaksiyada: mesaj yazılıb möhür yazılmasaydı, bilet
        // «cavablanmayıb» görünər və SLA hesabatı yanlış olardı.
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var cmd = new NpgsqlCommand(InsertReplySql, conn, tx))
        {
            cmd.Parameters.Add("@ticketId", NpgsqlDbType.Uuid).Value = ticketId;
            cmd.Parameters.Add("@senderId", NpgsqlDbType.Uuid).Value = actorId;
            cmd.Parameters.Add("@body", NpgsqlDbType.Text).Value = body.Trim();
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var cmd = new NpgsqlCommand(TouchFirstResponseSql, conn, tx))
        {
            cmd.Parameters.Add("@ticketId", NpgsqlDbType.Uuid).Value = ticketId;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    // ─────────────────────────── enum xəritəsi ───────────────────────────

    /// <summary>
    /// Domen → canlı <c>kompasos.support_channel</c> enum etiketi.
    /// Naməlum dəyər SÜKUTLA seçilmir — enum genişlənsə süzgəc yanlış nəticə verərdi.
    /// </summary>
    internal static string ChannelToDb(SupportChannel channel) => channel switch
    {
        SupportChannel.Technical => "TECHNICAL",
        SupportChannel.Internal => "INTERNAL",
        SupportChannel.Branch => "BRANCH",
        _ => throw new ArgumentOutOfRangeException(nameof(channel), channel, "Naməlum dəstək kanalı."),
    };

    /// <summary>
    /// Domen → <c>kompasos.ticket_status</c>.
    ///
    /// <para>
    /// <b>Uyğunsuzluq QƏSDƏN xəritələnir:</b> DB enum-unda beş etiket var
    /// (<c>OPEN, IN_PROGRESS, WAITING_CUSTOMER, CLOSED, RESOLVED</c>), domendə isə dörd.
    /// <see cref="SupportTicketStatus.Waiting"/> → <c>WAITING_CUSTOMER</c>; <c>IN_PROGRESS</c>
    /// domendə <c>Open</c>-in içindədir — süzgəc üçün ayrıca dəyər lazım deyil, çünki ekran
    /// «açıq» ilə «işlənir» arasında fərq göstərmir.
    /// </para>
    /// </summary>
    internal static string StatusToDb(SupportTicketStatus status) => status switch
    {
        SupportTicketStatus.Open => "OPEN",
        SupportTicketStatus.InProgress => "IN_PROGRESS",
        SupportTicketStatus.Waiting => "WAITING_CUSTOMER",
        SupportTicketStatus.Resolved => "RESOLVED",
        SupportTicketStatus.Closed => "CLOSED",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Naməlum bilet statusu."),
    };
}
