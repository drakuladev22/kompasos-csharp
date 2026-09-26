using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// <see cref="INotificationWriter"/> — <c>kompasos.notifications</c>-a yazır; oxuyan tərəf
/// <see cref="SupabaseNotificationInbox"/>-dur.
///
/// <para>
/// <b>Toplu yazı TƏK sorğudur</b> (<c>INSERT … SELECT FROM employees</c>): elan 200 işçiyə
/// gedəndə 200 gediş-gəliş pooler-in 15 bağlantılıq limitini uzun müddət tutardı. Alıcı
/// siyahısı da SQL-də qurulur — client tərəfdə işçi siyahısını oxuyub geri yazmaq
/// <c>LIMIT 200</c>-lük kataloqda işçiləri sükutla düşürərdi.
/// </para>
/// </summary>
public sealed class SupabaseNotificationWriter : TenantScopedRepositoryBase, INotificationWriter
{
    private readonly IConfigManager _config;

    public SupabaseNotificationWriter(IConfigManager config) => _config = config;

    internal const string InsertOneSql = @"
        INSERT INTO kompasos.notifications (tenant_id, recipient_id, category, title_az, body_az, is_critical)
        VALUES (@t, @recipient, @category, @title, @body, @critical)";

    /// <summary>
    /// Aktiv işçilərin hər birinə sətir. <c>@allStores</c> — filial süzgəci yoxdur (mağazası
    /// olmayan işçi də alır); əks halda yalnız <c>@stores</c>. Tenant süzgəci HƏMİŞƏ var.
    /// </summary>
    internal const string InsertForActiveEmployeesSql = @"
        INSERT INTO kompasos.notifications (tenant_id, recipient_id, category, title_az, body_az, is_critical)
        SELECT @t, e.id, @category, @title, @body, @critical
          FROM kompasos.employees e
         WHERE e.tenant_id = @t
           AND e.is_active = TRUE
           AND (@allStores OR e.store_id = ANY(@stores))
           AND (@except::uuid IS NULL OR e.id <> @except)";

    public async Task WriteAsync(
        TenantScope tenantScope, Guid recipientId, NotificationContent content, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        ArgumentNullException.ThrowIfNull(content);

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(InsertOneSql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@recipient", NpgsqlDbType.Uuid).Value = recipientId;
        AddContent(cmd, content);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> WriteToActiveEmployeesAsync(
        TenantScope tenantScope, IReadOnlyCollection<Guid>? storeIds, Guid? exceptEmployeeId,
        NotificationContent content, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        ArgumentNullException.ThrowIfNull(content);
        // Boş filial siyahısı «heç kim» deməkdir — «hamı»ya çevrilməməlidir.
        if (storeIds is { Count: 0 }) return 0;

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(InsertForActiveEmployeesSql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@allStores", NpgsqlDbType.Boolean).Value = storeIds is null;
        cmd.Parameters.Add("@stores", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value =
            (storeIds ?? Array.Empty<Guid>()).ToArray();
        cmd.Parameters.Add("@except", NpgsqlDbType.Uuid).Value = (object?)exceptEmployeeId ?? DBNull.Value;
        AddContent(cmd, content);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static void AddContent(NpgsqlCommand cmd, NotificationContent content)
    {
        cmd.Parameters.Add("@category", NpgsqlDbType.Text).Value = content.Category;
        cmd.Parameters.Add("@title", NpgsqlDbType.Text).Value = content.TitleAz;
        cmd.Parameters.Add("@body", NpgsqlDbType.Text).Value = content.BodyAz;
        cmd.Parameters.Add("@critical", NpgsqlDbType.Boolean).Value = content.IsCritical;
    }

    private async Task<NpgsqlDataSource> RequireSourceAsync(CancellationToken ct)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — bildiriş yazıla bilmədi.");
        return src;
    }
}
