using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Storage;

/// <summary>
/// Aylıq hesabatın alıcılarını <c>kompasos.employees.notification_email</c>-dən oxuyur.
///
/// <para>
/// <b>Ünvanı OLMAYAN işçilər ayrıca qaytarılır</b> (<see cref="ReportRecipients.MissingEmailNames"/>).
/// Onları sadəcə süzüb atsaydıq, ekran «hesabat bütün işçilərə göndərildi» yazardı — halbuki
/// ünvansız işçi onu heç vaxt görməyəcək. Bu, layihədə onlarla yerdə düzəldilmiş fail-silent
/// qüsur sinfidir.
/// </para>
///
/// <para>
/// <c>notification_email</c> DB-də domen tipidir (<c>USER-DEFINED</c>), ona görə SQL-də açıq
/// <c>::text</c> cast edilir — Npgsql naməlum OID-i <c>string</c>-ə avtomatik xəritələmir.
/// </para>
/// </summary>
public sealed class PostgresReportRecipientDirectory : TenantScopedRepositoryBase, IReportRecipientDirectory
{
    private readonly IConfigManager _config;

    public PostgresReportRecipientDirectory(IConfigManager config) => _config = config;

    public async Task<ReportRecipients> GetActiveRecipientsAsync(
        TenantScope scope, Guid tenantId, IReadOnlyCollection<Guid>? storeIds, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        AssertTenantMatch(scope, tenantId, "report_recipients.list");

        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        // `@stores IS NULL OR store_id = ANY(@stores)` — dinamik SQL qurmaq əvəzinə şərt
        // parametrdədir (100% parametrized SQL qaydası). Massiv olması brend hesabatı üçündür:
        // bir neçə filialın işçiləri bir sorğuda, `IN (...)` sətri yapışdırmadan.
        await using var cmd = new NpgsqlCommand(@"
            SELECT first_name, last_name, notification_email::text
              FROM kompasos.employees
             WHERE tenant_id = @t
               AND is_active = true
               AND data_anonymized_at IS NULL
               AND (@stores::uuid[] IS NULL OR store_id = ANY(@stores::uuid[]))
             ORDER BY last_name, first_name", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        // BOŞ massiv «hamısı» deyil: `= ANY('{}')` heç kimi qaytarmır — mağazasız seçim
        // faylın bütün şirkətlə paylaşılmasına SÜKUTLA çevrilməməlidir.
        cmd.Parameters.Add("@stores", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value =
            storeIds is null ? DBNull.Value : storeIds.ToArray();

        var emails = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var name = $"{(r.IsDBNull(0) ? string.Empty : r.GetString(0))} {(r.IsDBNull(1) ? string.Empty : r.GetString(1))}".Trim();
            var email = r.IsDBNull(2) ? null : r.GetString(2).Trim();

            if (string.IsNullOrWhiteSpace(email))
            {
                missing.Add(name.Length > 0 ? name : "(adsız işçi)");
                continue;
            }

            // Təkrarsızlaşdırma: eyni ünvan iki işçidə yazılıbsa Drive-a iki eyni icazə
            // göndərmək lazımsız sorğudur (kvota/rate limit).
            if (seen.Add(email)) emails.Add(email);
        }

        return new ReportRecipients(emails, missing);
    }

    private async Task<NpgsqlDataSource> RequireSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
                throw new InvalidOperationException(
                    "Postgres bağlantısı konfiqurasiya olunmayıb — hesabat alıcıları oxuna bilmədi.");
        return src;
    }
}
