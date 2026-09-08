using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;   // TenantScopedRepositoryBase
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// Telegram mesajının başlığındakı üç sətrin mənbəyi: <b>filial adı · işçinin adı (vəzifə)</b>.
///
/// <para>
/// <b>Niyə ayrıca dar port, mövcud <see cref="IEmployeeDirectory"/> deyil:</b> həmin port
/// AKTİV işçilərin SİYAHISINI qaytarır (<c>LIMIT 200</c> ilə) və ondan bir nəfəri tapmaq üçün
/// bütün siyahını çəkmək lazım gələrdi. Üstəlik müraciəti açan işçi sonradan deaktiv edilə
/// bilər — o zaman siyahıda ümumiyyətlə olmazdı və hazırlayıcı Telegram-da adsız bir mesaj
/// görərdi. Bu port konkret <c>employee_id</c> ilə oxuyur və <c>is_active</c> süzgəci
/// tətbiq ETMİR.
/// </para>
///
/// <para>
/// <b>Filial NULL ola bilər:</b> <c>employees.store_id</c> nullable-dır (mərkəzi ofis işçisi
/// heç bir filiala bağlı deyil). Belə halda <c>LEFT JOIN</c> boş ad qaytarır və use-case onu
/// tire ilə əvəzləyir — göndərişi ləğv etmir, çünki başlıq bəzəkdir, məzmun isə işdir.
/// </para>
/// </summary>
public sealed class SupabaseSupportSenderProfileSource : TenantScopedRepositoryBase, ISupportSenderProfileSource
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseSupportSenderProfileSource> _log;

    public SupabaseSupportSenderProfileSource(
        IConfigManager config, ILogger<SupabaseSupportSenderProfileSource> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>
    /// Ad sahələri <c>NOT NULL</c>-dur, vəzifə və filial isə JOIN-dən gəlir — hər ikisi
    /// <c>COALESCE</c> ilə boş sətrə endirilir ki, oxuyucu tərəfdə NULL yoxlaması təkrarlanmasın.
    /// </summary>
    internal const string SelectSql = @"
        SELECT COALESCE(s.name, ''),
               TRIM(e.first_name || ' ' || e.last_name),
               COALESCE(p.name_az, ''),
               e.store_id
          FROM kompasos.employees e
          LEFT JOIN kompasos.stores    s ON s.id = e.store_id
          LEFT JOIN kompasos.positions p ON p.id = e.position_id
         WHERE e.id = @emp
           AND (@tenantId::uuid IS NULL OR e.tenant_id = @tenantId)";

    public async Task<SupportSenderProfile?> GetAsync(
        TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            // Sükutlu `null` operatoru çaşdırardı: Telegram başlığı tire ilə gedəndə səbəbin
            // konfiqurasiya olduğu yalnız jurnaldan bilinir.
            _log.LogWarning("SUPPORT_PROFILE_NO_DSN — Postgres bağlantısı konfiqurasiya olunmayıb.");
            return null;
        }

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SelectSql, session.Connection);
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;

        return new SupportSenderProfile(
            StoreName: r.GetString(0),
            FullName: r.GetString(1),
            Position: r.GetString(2),
            // Filiallar arası danışıqda aktorun mənbə filiala aid olduğunu SERVERDƏN
            // yoxlamağın yeganə yolu budur — ekrandan gələn dəyərə etibar edilmir.
            StoreId: r.IsDBNull(3) ? (Guid?)null : r.GetGuid(3));
    }
}
