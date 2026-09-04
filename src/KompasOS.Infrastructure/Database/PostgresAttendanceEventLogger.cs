using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// Buferdən təkrar oynatma üçün dar port — <see cref="OfflineBufferDrainService"/>-in
/// istifadə etdiyi yol. <see cref="IAttendanceEventLogger.LogAsync"/>-dən İKİ fərqi var:
/// <list type="bullet">
///   <item>offline buferə TƏKRAR yazmır (sətir onsuz da buferdədir — əks halda hər drain
///         turu növbəni ikiqat artırardı);</item>
///   <item>yazıla bilmirsə İSTİSNA atır, yəni drain <c>MarkSyncedAsync</c> çağıra bilmir.</item>
/// </list>
/// </summary>
public interface IAttendanceEventReplayTarget
{
    Task ReplayAsync(AttendanceEvent evt, CancellationToken cancellationToken = default);
}

/// <summary>
/// Davamiyyət hadisəsi üçün hədəf cədvəl mövcud olmadıqda atılır. Ayrıca tip-dir ki, drain
/// bunu keçici şəbəkə xətasından ayıra bilsin (təkrar cəhd faydasızdır, lakin sətir
/// buferdə QALMALIDIR).
/// </summary>
public sealed class AttendanceEventTargetMissingException : InvalidOperationException
{
    public AttendanceEventTargetMissingException(string message) : base(message) { }
}

/// <summary>
/// <c>kompasos.attendance_events</c> cədvəlinə yazan Postgres impl-i.
///
/// <para>
/// <b>FAZA 6 / K-03 — SÜKUTLU, GERİ DÖNMƏZ MƏLUMAT İTKİSİ BAĞLANDI.</b> Canlı sxemdə
/// (schema-snapshot.json, 152 cədvəl) <c>attendance_events</c> YOXDUR. Köhnə davranış
/// «fail-open» idi: prob <c>false</c> qaytarır → INSERT atlanır → istisna atılmır. Offline
/// drain isə istisna görmədiyi üçün sətri <c>MarkSyncedAsync</c> ilə SİNXRONLAŞDI işarələyirdi.
/// Nəticə: giriş/çıxış hadisəsi nə DB-yə düşürdü, nə buferdə qalırdı — ayın sonunda davamiyyət
/// hesabatı boş olurdu.
/// </para>
///
/// <para>
/// <b>NİYƏ <c>attendance_records</c>-a YÖNƏLDİLMƏDİ.</b> Canlı <c>kompasos.attendance_records</c>
/// (21 sütun) araşdırıldı və real qarşılıq DEYİL:
/// <list type="number">
///   <item><c>attendance_records_employee_id_work_date_key</c> — UNIQUE <c>(employee_id, work_date)</c>,
///         yəni gündə İŞÇİ BAŞINA BİR sətir. <see cref="AttendanceEvent"/> isə gündə dörd hadisə
///         verir (<c>SessionStart</c>, <c>BreakStart</c>, <c>BreakEnd</c>, <c>SessionEnd</c>) —
///         yazılsaydı ilk üçü sonuncu ilə əvəz olunardı, yəni itki DAVAM edərdi.</item>
///   <item>Hadisə növü, cihaz və qeyd üçün sütun yoxdur (<c>event_type</c>/<c>device_uuid</c>/<c>note</c>).</item>
///   <item>Cədvəl səhər giriş TƏSDİQİ vəziyyət maşınıdır (<c>check_in_status</c>,
///         <c>verified_by</c>, <c>chk_attendance_verified</c>, <c>chk_attendance_rejected</c>) və
///         <c>AttendanceApprovalUseCase</c>-ə məxsusdur. Fasilə hadisələrini ora yazmaq təsdiq
///         axınının vəziyyətini korlayardı — audit-kritik cədvəldə last-write-wins effektidir,
///         CLAUDE.md bunu qadağan edir.</item>
/// </list>
/// Yeni cədvəl də YARADILMIR (bu port DDL yazmır). Seçilən yol: <b>hadisə itmir, buferdə qalır
/// və UCADAN görünür</b> — <see cref="LogAsync"/> hədəf yoxdursa <c>LogCritical</c> yazır və
/// sətri offline buferə salır; <see cref="ReplayAsync"/> isə
/// <see cref="AttendanceEventTargetMissingException"/> atır ki, drain sətri HEÇ VAXT
/// «sinxronlaşdı» işarələməsin. Cədvəl DDL ilə əlavə olunan kimi (prob TTL 10 dəq) buferdəki
/// hadisələr özləri axıb keçir.
/// </para>
/// </summary>
public sealed class PostgresAttendanceEventLogger : IAttendanceEventLogger, IAttendanceEventReplayTarget
{
    /// <summary>Yazı sorğusu — test cədvəl/sütun adlarını bununla kilidləyir.</summary>
    public const string InsertSql = @"
        INSERT INTO kompasos.attendance_events
            (tenant_id, employee_id, store_id, event_type, occurred_at, device_uuid, note)
        VALUES (@t, @e, @s, @ty, @o, @d, @n)";

    /// <summary>Hədəf cədvəlin mövcudluğu probu.</summary>
    public const string ProbeSql = "SELECT to_regclass('kompasos.attendance_events') IS NOT NULL";

    /// <summary>
    /// Hədəf yoxdursa istifadə olunan izahlı mesaj — həm log-a, həm istisnaya düşür ki,
    /// istifadəçi/operator «heç bir xəta yoxdur» ilə «heç nə yazılmır»-ı qarışdırmasın.
    /// </summary>
    public const string TargetMissingMessage =
        "kompasos.attendance_events cədvəli canlı sxemdə YOXDUR — davamiyyət hadisəsi DB-yə yazıla bilmir. "
        + "Hadisə offline buferdə SAXLANILIR (itmir), lakin cədvəl yaradılana qədər sinxronlaşmayacaq. "
        + "attendance_records real qarşılıq deyil (gündə işçi başına bir sətir, hadisə növü sütunu yoxdur).";

    private readonly IConfigManager _config;
    private readonly ILogger<PostgresAttendanceEventLogger> _log;
    private readonly IOfflineBuffer? _offlineBuffer;

    // ─────────────────────────────────────────────────────────────────────────
    // BUG FIX — CIRIQ OXU (torn read) BAĞLANDI.
    //
    // Əvvəl vəziyyət İKİ ayrı sahədə idi: `bool? _tableExists` (özü də iki hissəli —
    // hasValue + value) və `DateTimeOffset _tableCheckedAt`. Paralel `LogAsync`
    // çağırışları onları lock-suz və volatile-siz yazırdı. Bir thread `_tableExists`-i
    // `true`-dan yenidən yoxlayarkən başqa thread ARALIQ vəziyyəti oxuya bilirdi
    // (məs. `hasValue=true, value=false`) → INSERT ATLANIR, lakin aşağıdakı
    // `LogInformation("ATTENDANCE ...")` yenə də UĞUR kimi yazılırdı: audit sətri
    // DB-də yoxdur, app log-da isə «yazıldı» görünür.
    //
    // CLAUDE.md: Python versiyasındakı concurrency qüsur sinfi bu porta DAŞINMAMALIDIR.
    // Həll: iki dəyər TƏK dəyişməz `record`-dadır və referens `Volatile` ilə yazılır —
    // oxunan snapshot həmişə ÖZ-ÖZÜNƏ UYĞUNDUR (ya tam köhnə, ya tam yeni).
    // ─────────────────────────────────────────────────────────────────────────
    private sealed record SchemaProbe(bool TableExists, DateTimeOffset CheckedAt);

    private SchemaProbe? _schemaProbe;
    // Senior review #29 fix: cache TTL — DDL sonrası restart tələb etmirik,
    // proqram avtomatik yenidən yoxlayır (10 dəqiqədə bir).
    private static readonly TimeSpan SchemaCheckTtl = TimeSpan.FromMinutes(10);

    public PostgresAttendanceEventLogger(
        IConfigManager config,
        ILogger<PostgresAttendanceEventLogger> log,
        IOfflineBuffer? offlineBuffer = null)
    {
        _config = config;
        _log = log;
        _offlineBuffer = offlineBuffer;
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

    public async Task LogAsync(AttendanceEvent evt, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
        {
            // DSN yoxdursa da hadisə İTMİR — buferə düşür və DSN gələndə drain onu aparır.
            _log.LogWarning("ATTENDANCE_LOG_NO_DSN {Type} emp={Emp} — offline buferə keçir", evt.Type, evt.EmployeeId);
            await TryEnqueueOfflineAsync(evt, cancellationToken).ConfigureAwait(false);
            return;
        }

        try
        {
            await PersistAsync(src, evt, cancellationToken).ConfigureAwait(false);
            _log.LogInformation("ATTENDANCE {Type} tenant={T} emp={E} at={At} persisted=true",
                evt.Type, evt.TenantId, evt.EmployeeId, evt.OccurredAtUtc);
        }
        catch (AttendanceEventTargetMissingException ex)
        {
            // K-03: hədəf cədvəl yoxdur. Fail-open (sükutla at) QADAĞANDIR — hadisə buferə
            // salınır və CRITICAL log-a düşür. Kiosk axını çökdürmürük (istisna atmırıq),
            // çünki hadisə etibarlı şəkildə saxlanıldı; ancaq «persisted» iddiası yoxdur.
            _log.LogCritical("ATTENDANCE_LOG_NO_TARGET_TABLE {Type} emp={Emp} — {Reason}",
                evt.Type, evt.EmployeeId, ex.Message);
            await TryEnqueueOfflineAsync(evt, cancellationToken).ConfigureAwait(false);
        }
        catch (NpgsqlException ex) when (IsTransientConnectivity(ex))
        {
            // Yalnız connectivity xətalarında offline buffer-a düş — audit itmir, online-da drain olur.
            _log.LogWarning(ex, "ATTENDANCE_LOG_OFFLINE {Type} emp={Emp} — offline buffer-a keçir", evt.Type, evt.EmployeeId);
            await TryEnqueueOfflineAsync(evt, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            _log.LogWarning(ex, "ATTENDANCE_LOG_TIMEOUT {Type} emp={Emp} — offline buffer-a keçir", evt.Type, evt.EmployeeId);
            await TryEnqueueOfflineAsync(evt, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Digər exception-lar (sxem uyğunsuzluğu, permission və s.) — SESSƏSSİZ audit
            // itkisinə icazə YOX. Log Critical + throw ki, çağıran (KioskShellViewModel)
            // uğursuzluğu bilsin və istifadəçini məlumatlandırsın.
            _log.LogCritical(ex, "ATTENDANCE_LOG_FATAL {Type} emp={Emp} — audit itkisi riski", evt.Type, evt.EmployeeId);
            throw;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Drain yolu: buferə TƏKRAR yazmır və uğursuzluqda istisna atır — belə ki,
    /// <c>OfflineBufferDrainService</c> <c>MarkSyncedAsync</c>-ə çata bilməsin.
    /// </remarks>
    public async Task ReplayAsync(AttendanceEvent evt, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — buferlənmiş davamiyyət hadisəsi oynadıla bilmədi.");
        await PersistAsync(src, evt, cancellationToken).ConfigureAwait(false);
        _log.LogInformation("ATTENDANCE_REPLAYED {Type} tenant={T} emp={E} at={At}",
            evt.Type, evt.TenantId, evt.EmployeeId, evt.OccurredAtUtc);
    }

    /// <summary>
    /// Yeganə yazı yolu — hər iki port (canlı log və drain) bunu işlədir.
    /// Hədəf cədvəl yoxdursa <see cref="AttendanceEventTargetMissingException"/> atır.
    /// </summary>
    private async Task PersistAsync(NpgsqlDataSource src, AttendanceEvent evt, CancellationToken ct)
    {
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);

        // TƏK oxu — sonrakı qərarlar bu lokal snapshot-a əsaslanır, sahəyə təkrar
        // baş vurulmur (yenidən oxusaq başqa thread-in yazısı araya girə bilər).
        var probe = Volatile.Read(ref _schemaProbe);

        // Senior review #29 fix: TTL-lə cache — DDL sonrası restart tələb etmir.
        if (probe is null || DateTimeOffset.UtcNow - probe.CheckedAt > SchemaCheckTtl)
        {
            await using var check = new NpgsqlCommand(ProbeSql, conn);
            var exists = (bool)(await check.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? false);
            var previous = probe;
            probe = new SchemaProbe(exists, DateTimeOffset.UtcNow);
            Volatile.Write(ref _schemaProbe, probe);
            if (exists && previous?.TableExists == false)
                _log.LogInformation("attendance_events cədvəli aşkarlandı — event-lər indi DB-yə yazılır.");
        }

        if (!probe.TableExists)
            throw new AttendanceEventTargetMissingException(TargetMissingMessage);

        await using var cmd = new NpgsqlCommand(InsertSql, conn);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = evt.TenantId;
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = evt.EmployeeId;
        cmd.Parameters.Add("@s", NpgsqlDbType.Uuid).Value = (object?)evt.StoreId ?? DBNull.Value;
        cmd.Parameters.Add("@ty", NpgsqlDbType.Text).Value = evt.Type.ToString().ToUpperInvariant();
        cmd.Parameters.Add("@o", NpgsqlDbType.TimestampTz).Value = evt.OccurredAtUtc;
        cmd.Parameters.Add("@d", NpgsqlDbType.Text).Value = (object?)evt.DeviceUuid ?? DBNull.Value;
        cmd.Parameters.Add("@n", NpgsqlDbType.Text).Value = (object?)evt.Note ?? DBNull.Value;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task TryEnqueueOfflineAsync(AttendanceEvent evt, CancellationToken ct)
    {
        if (_offlineBuffer is null)
        {
            _log.LogError("Offline buffer registred deyil — ATTENDANCE event ITİR: {Type} emp={Emp}", evt.Type, evt.EmployeeId);
            return;
        }
        try
        {
            var payload = JsonSerializer.Serialize(evt);
            await _offlineBuffer.EnqueueAsync(evt.TenantId, "attendance_event", payload, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "OFFLINE_BUFFER_ENQUEUE_FAILED {Type} emp={Emp}", evt.Type, evt.EmployeeId);
        }
    }

    private static bool IsTransientConnectivity(NpgsqlException ex)
    {
        // Postgres SqlState connectivity kodları: 08xxx (Connection Exception).
        if (ex is PostgresException px && px.SqlState is { } state && state.StartsWith("08"))
            return true;
        // Socket-səviyyəli xətalar (host down, DNS, TLS)
        return ex.InnerException is System.Net.Sockets.SocketException
            or System.IO.IOException;
    }
}
