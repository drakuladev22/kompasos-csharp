using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;   // TenantScopedRepositoryBase
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// İşçinin öz texniki dəstək yazışmasının Postgres oxu tərəfi —
/// bax <see cref="ITechnicalSupportThreadSource"/>.
///
/// <para>
/// <b>«Oxundu» işarəsi <c>support_tickets.customer_last_read_at</c>-dır</b> — sxemdə məhz
/// bunun üçün var idi, lakin heç bir kod onu yazmırdı. Mesaj səviyyəli <c>read_at</c>
/// (<c>009</c>) SEÇİLMƏDİ: o, filial söhbətinin «qarşı filial oxudu» işarəsidir və texniki
/// kanalda hazırlayıcı tərəfinin mənasını daşıya bilər — iki tərəfin işarəsini bir sütunda
/// qarışdırmaq sayğacları bir-birinə bağlayardı.
/// </para>
///
/// <para>
/// <b>Vaxt serverindir</b> (<c>now()</c>) — müqayisə edilən <c>created_at</c> da server
/// vaxtıdır; client saatı yazılsaydı saat fərqi cavabı «oxunmuş» və ya əbədi «yeni» edərdi.
/// </para>
///
/// <para>
/// Bağlantı <c>OpenScopedAsync</c> ilədir (RLS GUC-ları) — <see cref="SupabaseBranchConversationSource"/>
/// ilə eyni səbəb. Hər sorğu <c>opened_by = @me</c> ilə bağlıdır: port başqasının yazışmasını
/// heç vaxt qaytarmır.
/// </para>
/// </summary>
public sealed class SupabaseTechnicalSupportThreadSource : TenantScopedRepositoryBase, ITechnicalSupportThreadSource
{
    /// <summary>Bir yazışmada göstərilən mesaj tavanı — patoloji uzun yazışma yaddaşı doldurmasın.</summary>
    internal const int MaxMessages = 500;

    private readonly IConfigManager _config;

    public SupabaseTechnicalSupportThreadSource(IConfigManager config)
        => _config = config ?? throw new ArgumentNullException(nameof(config));

    /// <summary>Açıq müraciət üstündür (<c>status &lt;&gt; 'CLOSED'</c> — <c>FindOpenTicketAsync</c> tərifi).</summary>
    internal const string LatestTicketSql = @"
        SELECT t.id, t.subject, (t.status = 'CLOSED'::kompasos.ticket_status) AS is_closed
          FROM kompasos.support_tickets t
         WHERE t.tenant_id = @t
           AND t.opened_by = @me
           AND t.channel = 'TECHNICAL'::kompasos.support_channel
         ORDER BY (t.status <> 'CLOSED'::kompasos.ticket_status) DESC, t.created_at DESC
         LIMIT 1";

    internal const string MessagesSql = @"
        SELECT m.id, m.body, m.created_at, m.is_from_developer
          FROM kompasos.support_messages m
         WHERE m.ticket_id = @ticket
           AND m.is_deleted = false
         ORDER BY m.created_at
         LIMIT @limit";

    internal const string CountUnreadSql = @"
        SELECT count(*)::int
          FROM kompasos.support_messages m
          JOIN kompasos.support_tickets t ON t.id = m.ticket_id
         WHERE t.tenant_id = @t
           AND t.opened_by = @me
           AND t.channel = 'TECHNICAL'::kompasos.support_channel
           AND m.is_from_developer = TRUE
           AND m.is_deleted = false
           AND m.created_at > COALESCE(t.customer_last_read_at, '-infinity'::timestamptz)";

    internal const string MarkReadSql = @"
        UPDATE kompasos.support_tickets
           SET customer_last_read_at = now()
         WHERE id = @ticket
           AND tenant_id = @t
           AND opened_by = @me";

    public async Task<MyTechnicalThread?> GetLatestAsync(
        TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);

        Guid ticketId;
        string subject;
        bool isClosed;
        await using (var cmd = new NpgsqlCommand(LatestTicketSql, session.Connection))
        {
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
            cmd.Parameters.Add("@me", NpgsqlDbType.Uuid).Value = employeeId;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
            ticketId = r.GetGuid(0);
            subject = r.GetString(1);
            isClosed = r.GetBoolean(2);
        }

        var messages = new List<MyTechnicalMessage>();
        await using (var cmd = new NpgsqlCommand(MessagesSql, session.Connection))
        {
            cmd.Parameters.Add("@ticket", NpgsqlDbType.Uuid).Value = ticketId;
            cmd.Parameters.Add("@limit", NpgsqlDbType.Integer).Value = MaxMessages;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                messages.Add(new MyTechnicalMessage(
                    r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateTimeOffset>(2), r.GetBoolean(3)));
        }

        return new MyTechnicalThread(ticketId, subject, isClosed, messages);
    }

    public async Task<int> CountUnreadRepliesAsync(
        TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(CountUnreadSql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@me", NpgsqlDbType.Uuid).Value = employeeId;
        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is int n ? n : 0;
    }

    public async Task MarkRepliesReadAsync(
        TenantScope tenantScope, Guid ticketId, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(MarkReadSql, session.Connection);
        cmd.Parameters.Add("@ticket", NpgsqlDbType.Uuid).Value = ticketId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@me", NpgsqlDbType.Uuid).Value = employeeId;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<NpgsqlDataSource> RequireSourceAsync(CancellationToken ct)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        // Boş nəticə «yazışma yoxdur» kimi oxunardı — səbəb gizlədilmir.
        return src ?? throw new InvalidOperationException(
            "Postgres bağlantısı konfiqurasiya olunmayıb — dəstək yazışması oxuna bilmədi.");
    }
}
