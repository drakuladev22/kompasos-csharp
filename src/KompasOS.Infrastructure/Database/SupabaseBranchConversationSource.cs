using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Infrastructure;   // TenantScopedRepositoryBase
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// Filiallar arası söhbət ekranının Postgres oxu tərəfi.
///
/// <para>
/// <b>Bağlantı <c>OpenScopedAsync</c> ilə açılır, <c>OpenConnectionAsync</c> ilə YOX:</b>
/// yalnız birincisi <c>app.tenant_id</c> və <c>app.user_id</c> GUC-larını qurur. GUC-suz
/// bağlantıda <c>support_tickets</c> üzərindəki RLS siyasəti sıfır sətir qaytarır və ekran
/// «danışıq yoxdur» göstərərdi — heç bir xəta atmadan. Bu, dəstək modulunda artıq bir dəfə
/// baş vermiş nasazlıq sinifidir.
/// </para>
/// </summary>
public sealed class SupabaseBranchConversationSource : TenantScopedRepositoryBase, IBranchConversationSource
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseBranchConversationSource> _log;

    public SupabaseBranchConversationSource(
        IConfigManager config, ILogger<SupabaseBranchConversationSource> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>
    /// «Qarşı filial» <c>CASE</c> ilə seçilir: sətirdə hansı tərəf BİZ deyiliksə, o göstərilir.
    /// Sayğac və son mesaj vaxtı JOIN ilə deyil, ALT-SORĞU ilə gəlir — JOIN bilet sətrini
    /// mesaj sayı qədər təkrarlayardı və <c>DISTINCT</c> ilə təmizləmək sıralamanı pozardı.
    /// </summary>
    internal const string ListSql = @"
        SELECT t.id,
               CASE WHEN t.from_store_id = @store THEN t.to_store_id ELSE t.from_store_id END,
               COALESCE(so.name, ''),
               t.subject,
               t.status::text,
               COALESCE((SELECT max(m.created_at) FROM kompasos.support_messages m
                          WHERE m.ticket_id = t.id AND m.is_deleted = false), t.created_at),
               (SELECT count(*) FROM kompasos.support_messages m
                 WHERE m.ticket_id = t.id
                   AND m.is_deleted = false
                   AND m.read_at IS NULL
                   AND m.sender_store_id IS DISTINCT FROM @store),
               t.is_urgent
          FROM kompasos.support_tickets t
          LEFT JOIN kompasos.stores so
                 ON so.id = CASE WHEN t.from_store_id = @store THEN t.to_store_id ELSE t.from_store_id END
         WHERE t.tenant_id = @tenantId
           AND t.channel = 'BRANCH'::kompasos.support_channel
           AND (t.from_store_id = @store OR t.to_store_id = @store)
         ORDER BY 6 DESC";

    public async Task<IReadOnlyList<BranchConversation>> ListForStoreAsync(
        TenantScope tenantScope, Guid storeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        if (storeId == Guid.Empty) return Array.Empty<BranchConversation>();

        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            _log.LogWarning("BRANCH_CHAT_NO_DSN — Postgres bağlantısı konfiqurasiya olunmayıb.");
            return Array.Empty<BranchConversation>();
        }

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(ListSql, session.Connection);
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = storeId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;

        var list = new List<BranchConversation>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new BranchConversation(
                TicketId: r.GetGuid(0),
                OtherStoreId: r.IsDBNull(1) ? Guid.Empty : r.GetGuid(1),
                OtherStoreName: r.GetString(2),
                Subject: r.GetString(3),
                Status: StatusFromDb(r.GetString(4)),
                LastMessageAt: r.GetFieldValue<DateTimeOffset>(5),
                UnreadCount: (int)r.GetInt64(6),
                IsUrgent: r.GetBoolean(7)));
        }
        return list;
    }

    internal const string MessagesSql = @"
        SELECT m.id, m.ticket_id, m.body, m.created_at, m.sender_id, m.sender_store_id,
               COALESCE(TRIM(e.first_name || ' ' || e.last_name), ''),
               COALESCE(s.name, ''),
               m.read_at
          FROM kompasos.support_messages m
          LEFT JOIN kompasos.employees e ON e.id = m.sender_id
          LEFT JOIN kompasos.stores    s ON s.id = m.sender_store_id
         WHERE m.ticket_id = @ticketId
           AND m.is_deleted = false
         ORDER BY m.created_at";

    public async Task<IReadOnlyList<BranchChatMessage>> MessagesAsync(
        TenantScope tenantScope, Guid ticketId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return Array.Empty<BranchChatMessage>();

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(MessagesSql, session.Connection);
        cmd.Parameters.Add("@ticketId", NpgsqlDbType.Uuid).Value = ticketId;

        var list = new List<BranchChatMessage>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new BranchChatMessage(
                MessageId: r.GetGuid(0),
                TicketId: r.GetGuid(1),
                Body: r.GetString(2),
                CreatedAt: r.GetFieldValue<DateTimeOffset>(3),
                SenderId: r.IsDBNull(4) ? (Guid?)null : r.GetGuid(4),
                SenderStoreId: r.IsDBNull(5) ? (Guid?)null : r.GetGuid(5),
                SenderName: r.GetString(6),
                SenderStoreName: r.GetString(7),
                ReadAt: r.IsDBNull(8) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(8)));
        }
        return list;
    }

    /// <summary>
    /// <c>IS DISTINCT FROM</c> QƏSDƏN: <c>&lt;&gt;</c> operatoru NULL ilə müqayisədə NULL
    /// qaytarır, yəni filialı bilinməyən (məsələn mərkəzi ofisdən yazılmış) mesaj HEÇ VAXT
    /// oxunmuş işarələnməzdi və badge əbədi qalardı.
    /// </summary>
    internal const string MarkReadSql = @"
        UPDATE kompasos.support_messages
           SET read_at = @at
         WHERE ticket_id = @ticketId
           AND read_at IS NULL
           AND is_deleted = false
           AND sender_store_id IS DISTINCT FROM @store";

    public async Task MarkReadAsync(
        TenantScope tenantScope, Guid ticketId, Guid readerStoreId, DateTimeOffset at,
        CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return;

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(MarkReadSql, session.Connection);
        cmd.Parameters.Add("@ticketId", NpgsqlDbType.Uuid).Value = ticketId;
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = readerStoreId;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = at;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Sxem enum-u ilə hərfi-hərfinə eyni — bax <c>SupabaseSupportTicketRepository</c>.</summary>
    private static SupportTicketStatus StatusFromDb(string s) => s.Trim().ToUpperInvariant() switch
    {
        "OPEN" => SupportTicketStatus.Open,
        "IN_PROGRESS" => SupportTicketStatus.InProgress,
        "WAITING_CUSTOMER" => SupportTicketStatus.Waiting,
        "RESOLVED" => SupportTicketStatus.Resolved,
        "CLOSED" => SupportTicketStatus.Closed,
        _ => throw new NotSupportedException($"Naməlum status DB-dən: {s}"),
    };
}
