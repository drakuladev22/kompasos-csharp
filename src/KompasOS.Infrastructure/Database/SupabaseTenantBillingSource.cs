using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Reminders;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// #30 — <see cref="ITenantBillingSource"/>-un Postgres implementasiyası.
///
/// <para>
/// <b>Mənbə CƏDVƏL DEYİL, GÖRÜNÜŞDÜR:</b> <c>kompasos.v_license_payment_reminders</c>
/// canlı sxemdə ARTIQ mövcuddur və məhz bu sual üçün yazılıb — «kimin ödənişi nə vaxt,
/// neçə gün qalıb, güzəşt bitibmi». Eyni hesabı C#-da təkrarlasaydıq iki fərqli
/// «gecikib» tərifi yaranardı: biri ekranda (görünüşdən), digəri xatırlatmada (koddan).
/// </para>
///
/// <para>
/// <b>Nə oxunmur:</b> lisenziya açarının hash-i, deaktivasiya səbəbi və digər sütunlar
/// bu axına lazım deyil — görünüş onları onsuz da vermir. Az sütun = az sızma səthi.
/// </para>
///
/// <para>
/// <b>Görünüş yoxdursa SÜKUTLA boş siyahı QAYTARILMIR:</b> boş siyahı «heç kimə xatırlatma
/// düşmür» kimi oxunardı və planlayıcı hər gün «0 göndərildi» yazıb sakit qalardı.
/// Açıq <see cref="NotSupportedException"/> atılır.
/// </para>
/// </summary>
public sealed class SupabaseTenantBillingSource : TenantScopedRepositoryBase, ITenantBillingSource
{
    /// <summary>
    /// <c>company_contact_email</c> boş olan sətir ATILIR: ünvansız müştəriyə xatırlatma
    /// göndərilə bilməz və onu siyahıda saxlamaq hər turda «uğursuz» sətri yaradardı.
    /// Sxemdə sütun <c>NOT NULL</c>-dur, lakin boş sətir hələ də mümkündür.
    /// </summary>
    internal const string ListSql = @"
        SELECT tenant_id, tenant_name, company_contact_email, next_payment_date
          FROM kompasos.v_license_payment_reminders
         WHERE status <> 'DEAKTIV'
           AND COALESCE(company_contact_email, '') <> ''
         ORDER BY next_payment_date NULLS LAST, tenant_name";

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseTenantBillingSource> _log;

    public SupabaseTenantBillingSource(
        IConfigManager config, ILogger<SupabaseTenantBillingSource> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<IReadOnlyList<TenantBilling>> ListAsync(
        TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new NotSupportedException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — ödəniş xatırlatmalarının "
                + "müştəri siyahısı oxuna bilmədi.");

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureViewAsync(session.Connection, ct).ConfigureAwait(false);

        var rows = new List<TenantBilling>();
        await using var cmd = new NpgsqlCommand(ListSql, session.Connection);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var expires = r.IsDBNull(3) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(3);
            rows.Add(new TenantBilling(
                r.GetGuid(0).ToString(),
                r.IsDBNull(1) ? "—" : r.GetString(1),
                r.GetString(2),
                expires));
        }

        _log.LogDebug("BILLING_SOURCE_LOADED count={Count}", rows.Count);
        return rows;
    }

    private bool? _viewExists;

    private async Task EnsureViewAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_viewExists == true) return;

        // `information_schema.tables` görünüşləri də saxlayır (`table_type = 'VIEW'`),
        // ona görə ayrıca `views` sorğusuna ehtiyac yoxdur.
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema = 'kompasos'
                               AND table_name = 'v_license_payment_reminders')", conn);
        _viewExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;

        if (_viewExists == false)
            throw new NotSupportedException(
                "kompasos.v_license_payment_reminders görünüşü canlı sxemdə mövcud deyil. "
                + "Ödəniş xatırlatmaları müştəri siyahısı olmadan icra edilə bilməz — "
                + "əsas sxem (00-base-schema.sql) tətbiq edilməlidir (CLAUDE.md §7).");
    }
}
