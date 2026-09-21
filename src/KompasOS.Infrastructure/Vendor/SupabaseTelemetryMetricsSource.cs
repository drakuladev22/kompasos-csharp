using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Vendor;

/// <summary>
/// #19 — <see cref="ITelemetryMetricsSource"/>-un Postgres implementasiyası.
///
/// <para>
/// <b>Dörd sayğac, DÖRD AYRI sorğu — JOIN YOX:</b> mənbə cədvəllər bir-birinə bağlı deyil
/// (davamiyyət, cərimə, sinxron münaqişəsi, çökmə). Onları tək sorğuda birləşdirmək ya
/// dekart hasilinə, ya da <c>FULL OUTER JOIN</c> zəncirinə aparardı və bir cədvəlin boş
/// olması digərlərinin sayını da sıfırlayardı.
/// </para>
///
/// <para>
/// <b>Hər sayğac AYRICA qorunur:</b> bir cədvəlin oxunmaması bütün hesabatı dayandırmır —
/// həmin sayğac sıfır qalır və səbəb loglanır. Telemetriya vendor üçün MƏSLƏHƏT
/// göstəricisidir; onun tam olmaması müştərinin işini dayandırmamalıdır.
/// </para>
///
/// <para>
/// <b>PII yoxdur:</b> hər sorğu <c>count(...)</c> qaytarır. Sətir səviyyəsində heç nə
/// oxunmur, ona görə ad/ID sızması struktur olaraq mümkün deyil.
/// </para>
/// </summary>
public sealed class SupabaseTelemetryMetricsSource : ITelemetryMetricsSource
{
    /// <summary>
    /// <c>crash_reports</c> kirayəçi-ANONİMDİR (<c>tenant_id</c> sütunu yoxdur), ona görə
    /// çökmə sayı bu quraşdırmanın ÜMUMİ sayıdır. Tək-tenant quraşdırmada bu düzgündür;
    /// çox-tenantlı serverdə isə say bölüşdürülə bilmir — bu, sxemin qərarıdır, kodun yox.
    /// </summary>
    internal const string CrashCountSql = @"
        SELECT count(*) FROM kompasos.crash_reports
         WHERE occurred_at >= @start AND occurred_at < @end";

    /// <summary>
    /// DAU = pəncərədə ƏN AZI BİR davamiyyət sətri olan FƏRQLİ işçi sayı.
    /// <c>DISTINCT</c> məcburidir: gündə iki dəfə giriş edən işçi iki dəfə sayılsaydı,
    /// göstərici «aktiv istifadəçi» yox, «hadisə sayı» olardı.
    /// </summary>
    internal const string DauSql = @"
        SELECT count(DISTINCT employee_id) FROM kompasos.attendance_records
         WHERE tenant_id = @tenantId AND created_at >= @start AND created_at < @end";

    internal const string FinesSql = @"
        SELECT count(*) FROM kompasos.fines
         WHERE tenant_id = @tenantId AND created_at >= @start AND created_at < @end";

    /// <summary>
    /// Vaxt sütunu <c>detected_at</c>-dır, <c>created_at</c> DEYİL.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> sorğu <c>created_at</c> yazırdı və Postgres hər tikdə
    /// <c>42703: column "created_at" does not exist</c> qaytarırdı. Metrik oxunmayanda
    /// SIFIR sayılır (qəsdən — bir metrik bütün telemetriya tikini dağıtmamalıdır), ona
    /// görə vendor panelində «konflikt sayı: 0» görünürdü. Bu, ən pis formadır: rəqəm
    /// VAR, inandırıcıdır və YANLIŞDIR — «oxuna bilmədi» ilə «konflikt yoxdur» eyni
    /// görünürdü. Digər üç sorğu yoxlanıldı, onların sütun adları sxemlə uyğundur.
    /// </para>
    /// </summary>
    internal const string ConflictsSql = @"
        SELECT count(*) FROM kompasos.sync_conflicts
         WHERE tenant_id = @tenantId AND detected_at >= @start AND detected_at < @end";

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseTelemetryMetricsSource> _log;

    public SupabaseTelemetryMetricsSource(
        IConfigManager config, ILogger<SupabaseTelemetryMetricsSource> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<TelemetryMetrics> CollectAsync(
        TenantScope scope, DateTimeOffset periodStart, DateTimeOffset periodEnd,
        CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        var version = AppVersion();

        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            _log.LogWarning("TELEMETRY_NO_DSN — sayğaclar sıfır qaytarılır.");
            return new TelemetryMetrics(0, 0, 0, 0, version);
        }

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        var dau = await CountAsync(session.Connection, DauSql, scope, periodStart, periodEnd, "dau", ct)
            .ConfigureAwait(false);
        var fines = await CountAsync(session.Connection, FinesSql, scope, periodStart, periodEnd, "fines", ct)
            .ConfigureAwait(false);
        var conflicts = await CountAsync(session.Connection, ConflictsSql, scope, periodStart, periodEnd, "conflicts", ct)
            .ConfigureAwait(false);
        var crashes = await CountAsync(session.Connection, CrashCountSql, scope: null, periodStart, periodEnd, "crashes", ct)
            .ConfigureAwait(false);

        return new TelemetryMetrics(dau, fines, conflicts, crashes, version);
    }

    /// <summary>
    /// Bir sayğac. <paramref name="scope"/> <c>null</c> olduqda tenant parametri ƏLAVƏ
    /// EDİLMİR — <c>crash_reports</c> kimi kirayəçi-anonim cədvəllər üçün.
    /// </summary>
    private async Task<int> CountAsync(
        NpgsqlConnection conn, string sql, TenantScope? scope,
        DateTimeOffset start, DateTimeOffset end, string metric, CancellationToken ct)
    {
        try
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            if (scope is not null)
                cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = scope.TenantId;
            cmd.Parameters.Add("@start", NpgsqlDbType.TimestampTz).Value = start;
            cmd.Parameters.Add("@end", NpgsqlDbType.TimestampTz).Value = end;

            var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return value is null or DBNull ? 0 : Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Bir sayğacın oxunmaması bütün hesabatı dayandırmır (bax sinif başlığı).
            _log.LogWarning(ex, "TELEMETRY_METRIC_FAILED metric={Metric} — sıfır sayılır.", metric);
            return 0;
        }
    }

    /// <summary>
    /// Quraşdırma versiyası. <c>InformationalVersion</c> üstünlük təşkil edir, çünki
    /// buraxılış etiketini (məs. <c>1.0.3+abc123</c>) o daşıyır; yoxdursa assembly versiyası.
    /// </summary>
    internal static string AppVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info)) return info!;
        return asm.GetName().Version?.ToString() ?? "0.0.0";
    }
}
