using System;
using System.Collections.Generic;
using System.Globalization;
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
/// Söhbət Arxivinin Postgres oxu tərəfi.
///
/// <para>
/// <b>Sxema-adaptiv:</b> <c>from_store_id</c>, <c>to_store_id</c>, <c>is_deleted</c> və
/// <c>sender_store_id</c> sütunları YALNIZ 009 miqrasiyasından sonra mövcuddur. Sorğuya
/// birbaşa yazsaydıq, miqrasiya tətbiq olunmamış bazada arxiv <c>42703</c> ilə dayanardı —
/// dəstək qutusunda məhz bu qüsur baş vermişdi (bax
/// <c>SupportInboxSchemaAdaptiveTests</c>). Sütunlar yoxdursa arxiv YENƏ işləyir: filiallar
/// arası kanal hələ mövcud olmadığı üçün itən məlumat da yoxdur.
/// </para>
/// </summary>
public sealed class SupabaseChatArchiveSource : TenantScopedRepositoryBase, IChatArchiveSource
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseChatArchiveSource> _log;
    private bool? _hasBranchColumns;

    public SupabaseChatArchiveSource(IConfigManager config, ILogger<SupabaseChatArchiveSource> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    private async Task<bool> HasBranchColumnsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_hasBranchColumns is bool known) return known;
        await using var probe = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.columns
                             WHERE table_schema = 'kompasos'
                               AND table_name = 'support_messages'
                               AND column_name = 'is_deleted')", conn);
        var found = (bool)(await probe.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        _hasBranchColumns = found;
        if (!found)
            _log.LogInformation("CHAT_ARCHIVE_NO_009 — 009 miqrasiyası tətbiq olunmayıb; arxiv məhdud rejimdə.");
        return found;
    }

    /// <summary>
    /// Marker əvəzləmələri SABİT sətir siyahısındandır (CLAUDE.md §4) — istifadəçi girişi
    /// bu fraqmentlərə heç vaxt daxil olmur.
    /// </summary>
    internal static string BuildListSql(bool has) => ListSqlTemplate
        .Replace("@@STORE@@", has ? "COALESCE(t.from_store_id, e.store_id)" : "e.store_id", StringComparison.Ordinal)
        .Replace("@@COUNTERPART@@", has ? "COALESCE(ts.name, '')" : "''", StringComparison.Ordinal)
        .Replace("@@CP_JOIN@@", has ? "LEFT JOIN kompasos.stores ts ON ts.id = t.to_store_id" : "", StringComparison.Ordinal)
        .Replace("@@DELETED_COUNT@@",
            has ? "(SELECT count(*) FROM kompasos.support_messages m WHERE m.ticket_id = t.id AND m.is_deleted)" : "0",
            StringComparison.Ordinal)
        // Hədəf filial üzrə uyğunluq — 009-suz bazada `to_store_id` sütunu YOXDUR, ona görə
        // şərt tamamilə düşür. Bu marker unudulmuşdu və arxiv məhz ona görə 42703 verirdi:
        // qalan bütün sütunlar adaptiv idi, bir dənəsi isə xam qalmışdı. Bir dənə kifayətdir.
        .Replace("@@CP_MATCH@@", has ? " OR t.to_store_id = @storeId" : "", StringComparison.Ordinal);

    internal const string ListSqlTemplate = @"
        SELECT t.id, t.channel::text, t.subject, t.status::text,
               COALESCE(so.name, ''),
               @@COUNTERPART@@,
               t.created_at,
               (SELECT max(m.created_at) FROM kompasos.support_messages m WHERE m.ticket_id = t.id),
               (SELECT count(*)          FROM kompasos.support_messages m WHERE m.ticket_id = t.id),
               @@DELETED_COUNT@@
          FROM kompasos.support_tickets t
          LEFT JOIN kompasos.employees e  ON e.id = t.opened_by
          LEFT JOIN kompasos.stores    so ON so.id = @@STORE@@
          @@CP_JOIN@@
         WHERE (@tenantId::uuid IS NULL OR t.tenant_id = @tenantId)
           AND (@channel::text  IS NULL OR t.channel::text = @channel)
           AND (@storeId::uuid  IS NULL OR @@STORE@@ = @storeId@@CP_MATCH@@)
           AND (@from::timestamptz IS NULL OR t.created_at >= @from)
           AND (@to::timestamptz   IS NULL OR t.created_at <= @to)
           AND (@search::text IS NULL
                OR t.subject ILIKE '%' || @search || '%'
                OR EXISTS (SELECT 1 FROM kompasos.support_messages m
                            WHERE m.ticket_id = t.id
                              AND m.body ILIKE '%' || @search || '%'))
         ORDER BY t.created_at DESC";

    public async Task<IReadOnlyList<ArchivedConversation>> ListAsync(
        TenantScope tenantScope, ChatArchiveFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        AssertTenantScope(tenantScope);

        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            _log.LogWarning("CHAT_ARCHIVE_NO_DSN — Postgres bağlantısı konfiqurasiya olunmayıb.");
            return Array.Empty<ArchivedConversation>();
        }

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        var has = await HasBranchColumnsAsync(session.Connection, ct).ConfigureAwait(false);

        var limit = filter.Limit is > 0 and <= 5000 ? filter.Limit : 500;
        await using var cmd = new NpgsqlCommand(
            BuildListSql(has) + " LIMIT " + limit.ToString(CultureInfo.InvariantCulture),
            session.Connection);

        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        cmd.Parameters.Add("@channel", NpgsqlDbType.Text).Value =
            filter.Channel is SupportChannel c ? ChannelToDb(c) : (object)DBNull.Value;
        cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = (object?)filter.StoreId ?? DBNull.Value;
        cmd.Parameters.Add("@from", NpgsqlDbType.TimestampTz).Value = (object?)filter.From ?? DBNull.Value;
        cmd.Parameters.Add("@to", NpgsqlDbType.TimestampTz).Value =
            filter.To is DateTimeOffset t ? t.Date.AddDays(1).AddTicks(-1) : (object)DBNull.Value;
        cmd.Parameters.Add("@search", NpgsqlDbType.Text).Value =
            string.IsNullOrWhiteSpace(filter.Search) ? (object)DBNull.Value : filter.Search.Trim();

        var rows = new List<ArchivedConversation>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new ArchivedConversation(
                TicketId: r.GetGuid(0),
                Channel: ChannelFromDb(r.GetString(1)),
                Subject: r.GetString(2),
                Status: StatusFromDb(r.GetString(3)),
                StoreName: r.GetString(4),
                CounterpartName: r.GetString(5),
                CreatedAt: r.GetFieldValue<DateTimeOffset>(6),
                LastMessageAt: r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7),
                MessageCount: (int)r.GetInt64(8),
                DeletedMessageCount: (int)r.GetInt64(9)));
        }
        return rows;
    }

    internal static string BuildMessagesSql(bool has) => MessagesSqlTemplate
        .Replace("@@DELETED@@", has ? "m.is_deleted" : "false", StringComparison.Ordinal)
        .Replace("@@SENDER_STORE@@", has ? "COALESCE(ss.name, '')" : "''", StringComparison.Ordinal)
        .Replace("@@SS_JOIN@@", has ? "LEFT JOIN kompasos.stores ss ON ss.id = m.sender_store_id" : "",
            StringComparison.Ordinal);

    /// <summary>
    /// <b>Silinmişlər DƏ gəlir</b> — arxivin bütün mənası budur. Gündəlik ekranlar
    /// <c>is_deleted = false</c> süzgəci qoyur, arxiv isə qoymur.
    /// </summary>
    internal const string MessagesSqlTemplate = @"
        SELECT m.id, m.body, m.created_at,
               COALESCE(TRIM(e.first_name || ' ' || e.last_name), ''),
               @@SENDER_STORE@@,
               m.is_from_developer, m.from_telegram,
               @@DELETED@@
          FROM kompasos.support_messages m
          LEFT JOIN kompasos.employees e ON e.id = m.sender_id
          @@SS_JOIN@@
         WHERE m.ticket_id = @ticketId
         ORDER BY m.created_at";

    public async Task<IReadOnlyList<ArchivedMessage>> MessagesAsync(
        TenantScope tenantScope, Guid ticketId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return Array.Empty<ArchivedMessage>();

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        var has = await HasBranchColumnsAsync(session.Connection, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(BuildMessagesSql(has), session.Connection);
        cmd.Parameters.Add("@ticketId", NpgsqlDbType.Uuid).Value = ticketId;

        var rows = new List<ArchivedMessage>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new ArchivedMessage(
                MessageId: r.GetGuid(0),
                Body: r.GetString(1),
                CreatedAt: r.GetFieldValue<DateTimeOffset>(2),
                SenderName: r.GetString(3),
                SenderStoreName: r.GetString(4),
                IsFromDeveloper: r.GetBoolean(5),
                FromTelegram: r.GetBoolean(6),
                IsDeleted: r.GetBoolean(7)));
        }
        return rows;
    }

    private static string ChannelToDb(SupportChannel c) => c switch
    {
        SupportChannel.Technical => "TECHNICAL",
        SupportChannel.Internal => "INTERNAL",
        SupportChannel.Branch => "BRANCH",
        _ => throw new ArgumentOutOfRangeException(nameof(c), c, "Naməlum kanal."),
    };

    private static SupportChannel ChannelFromDb(string s) => s.Trim().ToUpperInvariant() switch
    {
        "TECHNICAL" => SupportChannel.Technical,
        "INTERNAL" => SupportChannel.Internal,
        "BRANCH" => SupportChannel.Branch,
        _ => throw new NotSupportedException($"Naməlum kanal DB-dən: {s}"),
    };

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
