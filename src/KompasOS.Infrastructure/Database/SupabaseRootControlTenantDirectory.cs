using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// <see cref="IRootControlTenantDirectory"/>-nin <c>vendor.tenants</c> üzərində implementasiyası.
///
/// <para>
/// ⚠️ <b>Cədvəl <c>kompasos</c> sxemində DEYİL.</b> Əvvəlki versiya <c>kompasos.tenants</c>-dan
/// oxuyurdu və canlı bazada hər dəfə <c>42P01: relation "kompasos.tenants" does not exist</c>
/// alırdı — nəticədə Root Control-un şirkət seçicisi HƏMİŞƏ boş qalırdı, deməli heç bir Root
/// parametri saxlanıla bilmirdi. Cədvəl <c>vendor</c> sxemindədir (schema-snapshot.json).
/// </para>
///
/// <para>
/// Təsdiqlənmiş sxem:
/// <code>
///   vendor.tenants(
///       id                uuid NOT NULL DEFAULT gen_random_uuid(),  -- PK, cədvəlin ÖZ sətir açarı
///       tenant_id         uuid NOT NULL,      -- UNIQUE ← BİZƏ LAZIM OLAN
///       company_name      text NOT NULL,
///       license_key       text NOT NULL,
///       status            text NOT NULL DEFAULT 'ODENIS_GOZLENILIR',
///       last_payment_date date, next_payment_date date,
///       installed_at      timestamptz NOT NULL, last_checkin_at timestamptz,
///       supabase_ref, contact_email text,
///       created_at, updated_at timestamptz NOT NULL)
/// </code>
/// </para>
///
/// <para>
/// ⚠️ <b><c>id</c> və <c>tenant_id</c> AYRI sütunlardır.</b> Scope (<c>TenantScope.Create</c>,
/// <c>system_limits.tenant_id</c>, RLS GUC) üçün <c>tenant_id</c> lazımdır — <c>id</c> YOX.
/// Səhvən <c>id</c> götürülsə, Root parametrləri MÖVCUD OLMAYAN tenant-ə yazılar: INSERT
/// ya FK ilə düşər, ya da heç kimin oxumadığı sətir yaradar və istifadəçi «yadda saxlanıldı»
/// görüb dəyişikliyin tətbiq olunmadığını sonra kəşf edər. Ona görə SELECT-də <c>id</c>
/// bilərəkdən heç oxunmur.
/// </para>
///
/// <para>
/// Naxış <see cref="SupabaseRootControlService"/> ilə eynidir: eyni
/// <c>IConfigManager</c> → <c>DsnConverter.ToNpgsql</c> → <c>NpgsqlDataSource</c> zənciri,
/// eyni <see cref="SemaphoreSlim"/> ilə qorunan lazy init.
/// </para>
/// </summary>
public sealed class SupabaseRootControlTenantDirectory : IRootControlTenantDirectory
{
    /// <summary>
    /// Siyahı sorğusu. Test bunu kilidləyir: <c>vendor.tenants</c>-a getməli və <c>tenant_id</c>
    /// oxumalıdır — <c>id</c> YOX (bax sinif şərhindəki xəbərdarlıq).
    /// </summary>
    public const string ListSql =
        "SELECT tenant_id, company_name, status FROM vendor.tenants ORDER BY company_name";

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseRootControlTenantDirectory> _log;

    public SupabaseRootControlTenantDirectory(IConfigManager config, ILogger<SupabaseRootControlTenantDirectory> log)
    {
        _config = config;
        _log = log;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<(Guid TenantId, string CompanyName, string Status)>> ListAsync(
        CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Şirkət siyahısı oxuna bilmədi — verilənlər bazası bağlantısı (Postgres DSN) " +
                "konfiqurasiya olunmayıb. Əvvəlcə bağlantını quraşdırın.");

        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        // Sıralama `company_name` ilə — istifadəçi şirkəti adına görə axtarır, GUID-ə görə yox.
        await using var cmd = new NpgsqlCommand(ListSql, conn);

        var list = new List<(Guid, string, string)>();
        try
        {
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var tenantId = r.GetGuid(0);
                if (tenantId == Guid.Empty)
                {
                    // `TenantScope.Create` Guid.Empty-ni rədd edir (SEC-008). Belə sətir
                    // siyahını tamamilə sındırmasın deyə buraxılır, amma SÜKUTLA yox.
                    _log.LogWarning("vendor.tenants: tenant_id boş olan sətir buraxıldı ({Name})",
                        r.IsDBNull(1) ? "(adsız)" : r.GetString(1));
                    continue;
                }
                list.Add((tenantId,
                          r.IsDBNull(1) ? "(adsız şirkət)" : r.GetString(1),
                          r.IsDBNull(2) ? "" : r.GetString(2)));
            }
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            throw new InvalidOperationException(
                "`vendor.tenants` cədvəli tapılmadı — DB sxemi qurulmayıb və ya miqrasiya tətbiq edilməyib.", ex);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedColumn)
        {
            throw new InvalidOperationException(
                "`vendor.tenants` cədvəlində gözlənilən sütunlar (tenant_id, company_name, status) yoxdur — " +
                "sxem gözlənilən versiyada deyil.", ex);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            throw new InvalidOperationException(
                "`vendor.tenants` oxumaq üçün icazə yoxdur (RLS və ya rol məhdudiyyəti) — " +
                "vendor Root açarı ilə qoşulduğunuzu yoxlayın.", ex);
        }

        _log.LogInformation("Root Control: {Count} şirkət yükləndi.", list.Count);
        return list;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }
}
