using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// FAZA 6 — <c>kompasos.public_holidays</c> oxucusu.
///
/// <para>
/// <b>Nə sınmışdı:</b> rəsmi bayram təqvimi ÜMUMİYYƏTLƏ yox idi, ona görə illik məzuniyyət
/// gün sayımı bayram gününü də balansdan çıxarırdı — qayda işçinin ƏLEYHİNƏ səhv edirdi.
/// </para>
///
/// <para>
/// <b>Cədvəl yoxdursa BOŞ dəst qaytarılır, istisna ATILMIR</b> — bu, layihənin adi
/// fail-closed naxışından qəsdən fərqlidir. Səbəb: bayramsız hesablama YENƏ DÜZGÜNDÜR
/// (sadəcə işçiyə bir az az əlverişli), istisna atsaydıq isə təqvimi doldurulmamış hər
/// kirayəçidə məzuniyyət təsdiqi TAM DAYANARDI. Qoruma öz istifadəçisini
/// cəzalandırmamalıdır.
/// </para>
/// <para>
/// <see cref="IsConfiguredAsync"/> isə məhz bu fərqi GÖRÜNƏN edir: ekran «bayramlar nəzərə
/// alınmadı» xəbərdarlığını ona görə göstərə bilir.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SupabaseHolidayCalendar : TenantScopedRepositoryBase, IHolidayCalendar
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseHolidayCalendar> _log;

    private bool? _tableExists;

    public SupabaseHolidayCalendar(IConfigManager config, ILogger<SupabaseHolidayCalendar> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<IReadOnlySet<DateOnly>> HolidaysBetweenAsync(
        TenantScope scope, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        var empty = (IReadOnlySet<DateOnly>)new HashSet<DateOnly>();
        if (to < from) return empty;

        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return empty;

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        if (!await TableExistsAsync(session.Connection, ct).ConfigureAwait(false)) return empty;

        await using var cmd = new NpgsqlCommand(@"
            SELECT holiday_date
              FROM kompasos.public_holidays
             WHERE holiday_date BETWEEN @from AND @to
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@from", NpgsqlDbType.Date).Value = from;
        cmd.Parameters.Add("@to", NpgsqlDbType.Date).Value = to;
        AddTenant(cmd, scope);

        var days = new HashSet<DateOnly>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            days.Add(r.GetFieldValue<DateOnly>(0));
        return days;
    }

    public async Task<bool> IsConfiguredAsync(
        TenantScope scope, int year, CancellationToken ct = default)
    {
        AssertTenantScope(scope);

        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return false;

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        if (!await TableExistsAsync(session.Connection, ct).ConfigureAwait(false)) return false;

        await using var cmd = new NpgsqlCommand(@"
            SELECT EXISTS (
                SELECT 1 FROM kompasos.public_holidays
                 WHERE holiday_date >= @from AND holiday_date <= @to
                   AND (@t::uuid IS NULL OR tenant_id = @t))", session.Connection);
        cmd.Parameters.Add("@from", NpgsqlDbType.Date).Value = new DateOnly(year, 1, 1);
        cmd.Parameters.Add("@to", NpgsqlDbType.Date).Value = new DateOnly(year, 12, 31);
        AddTenant(cmd, scope);

        return (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    private async Task<bool> TableExistsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return true;

        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'public_holidays')", conn);
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;

        if (!exists && _tableExists is null)
            // BİR dəfə xəbərdarlıq: hər sorğuda loglasaydıq fayl dolar və real problemlər
            // itərdi. Cədvəlin yoxluğu nasazlıq DEYİL — miqrasiya hələ tətbiq edilməyib.
            _log.LogInformation(
                "PUBLIC_HOLIDAYS_TABLE_MISSING — illik məzuniyyət gün sayımı bayramsız davam " +
                "edir (installer/migrations/003 tətbiq edilməyib).");

        _tableExists = exists;
        return exists;
    }

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;
}
