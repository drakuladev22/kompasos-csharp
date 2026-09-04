using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// <see cref="INotificationInbox"/>-un <c>kompasos.notifications</c> üzərində implementasiyası.
///
/// <para>
/// <b>CANLI SXEM</b> (schema-snapshot ilə təsdiqlənib):
/// <code>
/// kompasos.notifications(
///     id uuid, tenant_id uuid NOT NULL, recipient_id uuid NULL,
///     category text NOT NULL, title_az text NOT NULL, body_az text NOT NULL,
///     is_critical bool NOT NULL, email_sent bool NOT NULL, email_sent_at timestamptz NULL,
///     read_at timestamptz NULL, created_at timestamptz NOT NULL,
///     email_attempts smallint NOT NULL, email_error text NULL,
///     email_next_attempt_at timestamptz NULL)
/// </code>
/// E-poçt sütunları BU PORTUN İŞİ DEYİL — onlar göndərmə növbəsinin vəziyyətidir, oxu
/// tərəfinə heç nə əlavə etmir və qəsdən seçilmir.
/// </para>
/// </summary>
public sealed class SupabaseNotificationInbox : TenantScopedRepositoryBase, INotificationInbox
{
    private readonly IConfigManager _config;

    public SupabaseNotificationInbox(IConfigManager config) => _config = config;

    /// <summary>
    /// <b>ŞƏXSİ + YAYIM.</b> <c>recipient_id = @me OR recipient_id IS NULL</c> — ikinci şərt
    /// olmasaydı tenant-ə yayımlanan bildirişlər heç kimin qutusunda görünməzdi.
    /// </summary>
    internal const string ListRecentSql = @"
        SELECT id, category, title_az, body_az, is_critical,
               (recipient_id IS NULL) AS is_broadcast,
               created_at, read_at
          FROM kompasos.notifications
         WHERE tenant_id = @t
           AND (recipient_id = @me OR recipient_id IS NULL)
         ORDER BY created_at DESC
         LIMIT @limit";

    /// <summary>
    /// <b>Yalnız ŞƏXSİ sətirlər.</b> <c>recipient_id IS NOT NULL</c> şərti qəsdəndir: yayım
    /// sətri bütün şirkətə aiddir və onu bir nəfərin oxuması digərlərinin bildirişini
    /// sükutla yox edərdi.
    /// </summary>
    internal const string MarkPersonalReadSql = @"
        UPDATE kompasos.notifications
           SET read_at = now()
         WHERE tenant_id = @t
           AND recipient_id = @me
           AND read_at IS NULL";

    public async Task<IReadOnlyList<InboxNotification>> ListRecentAsync(
        TenantScope tenantScope, Guid employeeId, int limit, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        if (limit <= 0) throw new ArgumentOutOfRangeException(nameof(limit), "Limit müsbət olmalıdır.");

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(ListRecentSql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@me", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@limit", NpgsqlDbType.Integer).Value = limit;

        var list = new List<InboxNotification>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new InboxNotification(
                Id: r.GetGuid(0),
                Category: r.GetString(1),
                TitleAz: r.GetString(2),
                BodyAz: r.GetString(3),
                IsCritical: r.GetBoolean(4),
                IsBroadcast: r.GetBoolean(5),
                CreatedAt: r.GetFieldValue<DateTimeOffset>(6),
                ReadAt: r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7)));
        }
        return list;
    }

    public async Task<int> MarkPersonalAsReadAsync(
        TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(MarkPersonalReadSql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@me", NpgsqlDbType.Uuid).Value = employeeId;

        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<NpgsqlDataSource> RequireSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
                throw new InvalidOperationException(
                    "Postgres bağlantısı konfiqurasiya olunmayıb — bildirişlər oxuna bilmədi.");
        return src;
    }
}
