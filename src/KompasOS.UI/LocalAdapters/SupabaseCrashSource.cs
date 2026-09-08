using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Developer;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.UI.LocalAdapters;

/// <summary>
/// #41 — <see cref="ICrashSource"/>-un Postgres implementasiyası.
///
/// <para>
/// <b>Nə sınmışdı:</b> istehsalat konteynerində <c>InMemoryCrashSource</c> qeydiyyatdan
/// keçmişdi və o, <b>UYDURMA çökmələr</b> qaytarırdı — kodun içində sabit yeddi sətir
/// («fp-a1 / NullReferenceException / tenant-anon-01»). Developer Console hər açılışda eyni
/// saxta hesabatı göstərirdi; müştəridə baş verən REAL çökmə isə heç vaxt görünmürdü.
/// </para>
///
/// <para>
/// <b>Cədvəl canlı sxemdə VAR:</b> <c>kompasos.crash_reports</c>
/// (<c>anonymous_tenant_ref</c>, <c>app_version</c>, <c>exception_type</c>,
/// <c>fingerprint</c>, <c>occurred_at</c>). Yəni uydurma məlumatın texniki səbəbi yox idi.
/// </para>
///
/// <para>
/// <b>PII qadağası sxemdədir:</b> cədvəldə kirayəçi ADI yox, <c>anonymous_tenant_ref</c>
/// saxlanılır. Bu adapter də məhz onu oxuyur — çökmə hesabatı vendor tərəfə gedən yoldur və
/// müştərini identifikasiya etməməlidir.
/// </para>
/// </summary>
public sealed class SupabaseCrashSource : ICrashSource
{
    /// <summary>
    /// Bir sorğuda qaytarılan maksimum sətir. <b>Root parametri DEYİL</b> — konsolun
    /// sığdırma həddidir; qruplaşdırma onsuz da barmaq izinə görə aparılır və ən tez-tez
    /// təkrarlanan çökmə sıralamada ƏVVƏLdədir.
    /// </summary>
    public const int MaxRows = 2000;

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseCrashSource> _log;

    public SupabaseCrashSource(IConfigManager config, ILogger<SupabaseCrashSource> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>
    /// <c>stack_trace</c> QƏSDƏN oxunmur: konsol yalnız qruplaşdırma və tezlik göstərir,
    /// izin özü isə hər sətirdə kilobaytlarla mətndir və 2000 sətir üçün lazımsız yükdür.
    /// </summary>
    internal const string SelectSql = @"
        SELECT c.fingerprint, c.exception_type, c.app_version, c.anonymous_tenant_ref,
               c.occurred_at, COALESCE(c.os_version, '')
          FROM kompasos.crash_reports c
         WHERE c.occurred_at >= @since
         ORDER BY c.occurred_at DESC";

    public async Task<IReadOnlyList<CrashRecord>> RecentAsync(
        int lookbackDays = 7, CancellationToken ct = default)
    {
        // 1–365 gün: sıfır heç nə qaytarmaz, illik pəncərə isə konsolu yükləyər.
        var days = lookbackDays is > 0 and <= 365 ? lookbackDays : 7;

        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            _log.LogWarning("CRASH_SOURCE_NO_DSN — Postgres bağlantısı konfiqurasiya olunmayıb.");
            return Array.Empty<CrashRecord>();
        }

        // `crash_reports` kirayəçi-ANONİMDİR (tenant_id sütunu yoxdur) — ona görə scope
        // açılmır, adi bağlantı kifayətdir.
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectSql + " LIMIT " + MaxRows.ToString(CultureInfo.InvariantCulture), conn);
        cmd.Parameters.Add("@since", NpgsqlDbType.TimestampTz).Value =
            DateTimeOffset.UtcNow.AddDays(-days);

        var rows = new List<CrashRecord>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new CrashRecord(
                Fingerprint: r.GetString(0),
                ExceptionType: r.GetString(1),
                AppVersion: r.GetString(2),
                AnonymousTenantRef: r.GetString(3),
                OccurredAt: r.GetFieldValue<DateTimeOffset>(4),
                OsVersion: r.GetString(5)));
        }

        return rows;
    }
}
